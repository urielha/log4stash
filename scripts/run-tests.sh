#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
COMPOSE_FILE="${REPO_ROOT}/docker-compose.test.yml"

ES_PASSWORD="${ES_PASSWORD:-TestPassword123!}"
DEFAULT_ES_VERSION="8.19.26"
ALL_ES_VERSIONS=("8.19.26" "9.5.7")

ACTIVE_PROJECT=""
ACTIVE_ES_VERSION="${DEFAULT_ES_VERSION}"
COVERAGE_DIR=""
COVERAGE_DIR_OWNED="0"

usage() {
  cat <<EOF
Usage: $(basename "$0") <mode> [options]

Modes:
  unit [--coverage] [--coverage-out <dir>]
                                           Run unit tests in Docker (no Elasticsearch;
                                           excludes Stress category).
  stress [--stable] [--coverage] [--coverage-out <dir>]
                                           Run async stress tests in Docker (no Elasticsearch).
                                           With --stable, excludes KnownBug and RaceProbe tests.
                                           Set STRESS_MULTIPLIER=<N> to scale event volume.
  integration [es_version] [--coverage] [--coverage-out <dir>]
                                           Run integration tests against ES plain + secure
                                           (default es_version: ${DEFAULT_ES_VERSION}).
  all [--coverage] [--coverage-out <dir>]
                                           Run unit tests (excluding Stress), then integration
                                           tests against ES ${ALL_ES_VERSIONS[0]} and ES ${ALL_ES_VERSIONS[1]}.
                                           With --coverage, merges Coverlet coverage across runs.
  pack                                     Pack NuGet (.nupkg + .snupkg) in Docker and verify contents.

Options:
  --stable                                 (stress mode) Exclude KnownBug and RaceProbe tests.
  --coverage                               Collect Coverlet coverage (json and cobertura).
  --coverage-out <dir>                     Write coverage files to <dir> (implies --coverage)
                                           and preserve <dir> after exit.
EOF
}

cleanup_project() {
  local project="$1"
  local es_version="$2"
  if [[ -n "${project}" ]]; then
    ES_VERSION="${es_version}" ES_PASSWORD="${ES_PASSWORD}" \
      docker compose -f "${COMPOSE_FILE}" -p "${project}" down -v --remove-orphans >/dev/null 2>&1 || true
  fi
}

cleanup() {
  if [[ -n "${ACTIVE_PROJECT}" ]]; then
    cleanup_project "${ACTIVE_PROJECT}" "${ACTIVE_ES_VERSION}"
    ACTIVE_PROJECT=""
  fi
  if [[ "${COVERAGE_DIR_OWNED}" == "1" && -n "${COVERAGE_DIR}" && -d "${COVERAGE_DIR}" ]]; then
    rm -rf "${COVERAGE_DIR}" || true
    COVERAGE_DIR=""
    COVERAGE_DIR_OWNED="0"
  fi
}
trap cleanup EXIT INT TERM

ensure_coverage_dir() {
  if [[ -z "${COVERAGE_DIR}" ]]; then
    COVERAGE_DIR="$(mktemp -d)"
    COVERAGE_DIR_OWNED="1"
    chmod 777 "${COVERAGE_DIR}"
  fi
}

run_dotnet_test_in_container() {
  local project="$1"
  local es_version="$2"
  local csproj="$3"
  local extra_dotnet_args="$4"
  local coverage="$5"
  local merge_coverage="$6"

  local -a compose_run_args=(
    run --rm --no-deps
    -e "CSPROJ=${csproj}"
    -e "EXTRA_DOTNET_ARGS=${extra_dotnet_args}"
    -e "COLLECT_COVERAGE=${coverage}"
    -e "MERGE_COVERAGE=${merge_coverage}"
  )

  if [[ "${coverage}" == "1" ]]; then
    ensure_coverage_dir
    compose_run_args+=(-v "${COVERAGE_DIR}:/coverage")
  fi

  if [[ -n "${STRESS_MULTIPLIER:-}" ]]; then
    compose_run_args+=(-e "STRESS_MULTIPLIER=${STRESS_MULTIPLIER}")
  fi

  ES_VERSION="${es_version}" ES_PASSWORD="${ES_PASSWORD}" \
    docker compose -f "${COMPOSE_FILE}" -p "${project}" "${compose_run_args[@]}" \
    test-runner /bin/bash -euo pipefail -c '
      rm -rf /tmp/work
      mkdir -p /tmp/work
      cp -a /repo/global.json /repo/icon.png /repo/README.md /repo/src /tmp/work/
      rm -rf /tmp/work/src/*/bin /tmp/work/src/*/obj
      cd /tmp/work

      declare -a test_args=(test "${CSPROJ}")
      if [[ -n "${EXTRA_DOTNET_ARGS}" ]]; then
        # shellcheck disable=SC2206
        test_args+=(${EXTRA_DOTNET_ARGS})
      fi

      if [[ "${COLLECT_COVERAGE}" == "1" ]]; then
        test_args+=(
          -p:CollectCoverage=true
          -p:CoverletOutput=/coverage/
          -p:CoverletOutputFormat=\"json,cobertura\"
          -p:Include="[log4stash]*"
        )
        if [[ "${MERGE_COVERAGE}" == "1" && -f /coverage/coverage.json ]]; then
          test_args+=(-p:MergeWith=/coverage/coverage.json)
        fi
      fi

      dotnet "${test_args[@]}"
      if [[ "${COLLECT_COVERAGE}" == "1" ]]; then
        chmod a+r /coverage/* 2>/dev/null || true
      fi
    '
}

run_unit() {
  local coverage="$1"
  local project="log4stash-test-unit"
  ACTIVE_PROJECT="${project}"
  ACTIVE_ES_VERSION="${DEFAULT_ES_VERSION}"

  echo "==> Running unit tests (coverage=${coverage})..."
  run_dotnet_test_in_container \
    "${project}" \
    "${DEFAULT_ES_VERSION}" \
    "src/log4stash.UnitTests/log4stash.UnitTests.csproj" \
    "--filter TestCategory!=Stress" \
    "${coverage}" \
    "0"

  cleanup_project "${project}" "${DEFAULT_ES_VERSION}"
  ACTIVE_PROJECT=""
}

run_stress() {
  local coverage="$1"
  local stable="$2"
  local project="log4stash-test-stress"
  ACTIVE_PROJECT="${project}"
  ACTIVE_ES_VERSION="${DEFAULT_ES_VERSION}"

  local filter="TestCategory=Stress"
  if [[ "${stable}" == "1" ]]; then
    filter="TestCategory=Stress&TestCategory!=KnownBug&TestCategory!=RaceProbe"
  fi

  echo "==> Running stress tests (stable=${stable}, coverage=${coverage}, multiplier=${STRESS_MULTIPLIER:-1})..."
  run_dotnet_test_in_container \
    "${project}" \
    "${DEFAULT_ES_VERSION}" \
    "src/log4stash.UnitTests/log4stash.UnitTests.csproj" \
    "--filter ${filter} --logger console;verbosity=normal" \
    "${coverage}" \
    "0"

  cleanup_project "${project}" "${DEFAULT_ES_VERSION}"
  ACTIVE_PROJECT=""
}

run_integration() {
  local es_version="$1"
  local coverage="$2"
  local merge_coverage="$3"
  local project="log4stash-test-${es_version//./-}"

  ACTIVE_PROJECT="${project}"
  ACTIVE_ES_VERSION="${es_version}"

  echo "==> Starting Elasticsearch ${es_version} (es-plain + es-secure)..."
  ES_VERSION="${es_version}" ES_PASSWORD="${ES_PASSWORD}" \
    docker compose -f "${COMPOSE_FILE}" -p "${project}" up -d --wait es-plain es-secure

  echo "==> Running integration tests against Elasticsearch ${es_version} (coverage=${coverage}, merge=${merge_coverage})..."
  run_dotnet_test_in_container \
    "${project}" \
    "${es_version}" \
    "src/log4stash.IntegrationTests/log4stash.IntegrationTests.csproj" \
    "--settings /tmp/work/src/integration.runsettings" \
    "${coverage}" \
    "${merge_coverage}"

  echo "==> Tearing down Elasticsearch ${es_version}..."
  cleanup_project "${project}" "${es_version}"
  ACTIVE_PROJECT=""
}

run_pack() {
  local project="log4stash-pack"
  ACTIVE_PROJECT="${project}"
  ACTIVE_ES_VERSION="${DEFAULT_ES_VERSION}"

  echo "==> Packing log4stash NuGet package in Docker..."
  ES_VERSION="${DEFAULT_ES_VERSION}" ES_PASSWORD="${ES_PASSWORD}" \
    docker compose -f "${COMPOSE_FILE}" -p "${project}" \
    run --rm --no-deps test-runner /bin/bash -euo pipefail -c '
      cd /tmp
      rm -rf /tmp/work /tmp/nupkg
      mkdir -p /tmp/work /tmp/nupkg
      cp -a --no-preserve=ownership /repo/. /tmp/work/
      rm -rf /tmp/work/src/*/bin /tmp/work/src/*/obj
      cd /tmp/work
      git config --global --add safe.directory /tmp/work

      dotnet pack src/log4stash/log4stash.csproj -c Release -p:ContinuousIntegrationBuild=true -o /tmp/nupkg

      pwsh -NoProfile -Command '\''
        $ErrorActionPreference = "Stop"
        Add-Type -AssemblyName System.IO.Compression.FileSystem

        $nupkg = Get-ChildItem -Path /tmp/nupkg -Filter "*.nupkg" | Select-Object -First 1
        $snupkg = Get-ChildItem -Path /tmp/nupkg -Filter "*.snupkg" | Select-Object -First 1
        if (-not $nupkg) { throw "Missing .nupkg output in /tmp/nupkg" }
        if (-not $snupkg) { throw "Missing .snupkg output in /tmp/nupkg" }

        $zip = [IO.Compression.ZipFile]::OpenRead($nupkg.FullName)
        try {
          $entries = @($zip.Entries.FullName)
        } finally {
          $zip.Dispose()
        }

        Write-Host "Verified $($nupkg.Name) entries:"
        $entries | Sort-Object | ForEach-Object { Write-Host "  $_" }

        $requiredNupkg = @(
          "lib/netstandard2.0/log4stash.dll",
          "lib/netstandard2.0/log4stash.xml",
          "lib/net472/log4stash.dll",
          "lib/net472/log4stash.xml",
          "lib/net10.0/log4stash.dll",
          "lib/net10.0/log4stash.xml",
          "icon.png",
          "README.md"
        )
        foreach ($req in $requiredNupkg) {
          if ($entries -notcontains $req) {
            throw "Missing required .nupkg entry: $req"
          }
        }

        $szip = [IO.Compression.ZipFile]::OpenRead($snupkg.FullName)
        try {
          $sentries = @($szip.Entries.FullName)
        } finally {
          $szip.Dispose()
        }

        Write-Host "Verified $($snupkg.Name) entries:"
        $sentries | Sort-Object | ForEach-Object { Write-Host "  $_" }

        $requiredSnupkg = @(
          "lib/netstandard2.0/log4stash.pdb",
          "lib/net472/log4stash.pdb",
          "lib/net10.0/log4stash.pdb"
        )
        foreach ($req in $requiredSnupkg) {
          if ($sentries -notcontains $req) {
            throw "Missing required .snupkg entry: $req"
          }
        }
      '\''
    '

  cleanup_project "${project}" "${DEFAULT_ES_VERSION}"
  ACTIVE_PROJECT=""
}

main() {
  if [[ $# -lt 1 ]]; then
    usage
    exit 1
  fi

  local mode="$1"
  shift

  local coverage="0"
  local coverage_out=""
  local stable="0"
  local es_version="${DEFAULT_ES_VERSION}"
  local es_version_set="0"

  while [[ $# -gt 0 ]]; do
    case "$1" in
      --stable)
        if [[ "${mode}" != "stress" ]]; then
          echo "Error: --stable is only supported with stress mode." >&2
          usage
          exit 1
        fi
        stable="1"
        ;;
      --coverage)
        coverage="1"
        ;;
      --coverage-out)
        if [[ $# -lt 2 || -z "$2" ]]; then
          echo "Error: --coverage-out requires a directory argument." >&2
          usage
          exit 1
        fi
        coverage="1"
        coverage_out="$2"
        shift
        ;;
      --coverage-out=*)
        coverage_out="${1#*=}"
        if [[ -z "${coverage_out}" ]]; then
          echo "Error: --coverage-out requires a directory argument." >&2
          usage
          exit 1
        fi
        coverage="1"
        ;;
      -h|--help)
        usage
        exit 0
        ;;
      *)
        if [[ "${mode}" == "integration" && "${es_version_set}" == "0" ]]; then
          es_version="$1"
          es_version_set="1"
        else
          echo "Unknown argument: $1" >&2
          usage
          exit 1
        fi
        ;;
    esac
    shift
  done

  if [[ -n "${coverage_out}" ]]; then
    mkdir -p "${coverage_out}"
    COVERAGE_DIR="$(cd "${coverage_out}" && pwd)"
    COVERAGE_DIR_OWNED="0"
  fi

  case "${mode}" in
    unit)
      run_unit "${coverage}"
      ;;
    stress)
      run_stress "${coverage}" "${stable}"
      ;;
    integration)
      run_integration "${es_version}" "${coverage}" "0"
      ;;
    all)
      run_unit "${coverage}"
      for ver in "${ALL_ES_VERSIONS[@]}"; do
        run_integration "${ver}" "${coverage}" "${coverage}"
      done
      ;;
    pack)
      run_pack
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "Unknown mode: ${mode}" >&2
      usage
      exit 1
      ;;
  esac
}

main "$@"
