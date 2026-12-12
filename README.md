log4stash
=====================

[![CI][GitHubActionsImg]][github-actions]
[![NuGet][NuGetVersionImg]][nuget]
[![NuGet Downloads][NuGetDownloadsImg]][nuget]
[![License][LicenseImg]][license]

log4stash is a [log4net](https://logging.apache.org/log4net/) appender to log messages to the [ElasticSearch](https://www.elastic.co/elasticsearch) document database. ElasticSearch offers robust full-text search engine and analyzation so that errors and messages can be indexed quickly and searched easily.

log4stash provides a few logging filters similar to the filters on [logstash](https://www.elastic.co/logstash).

The origin of log4stash is [@jptoto](https://github.com/jptoto)'s [log4net.ElasticSearch](https://github.com/jptoto/log4net.ElasticSearch) repository.

log4stash uses `System.Net.Http.HttpClient` and depends on `log4net` and `Newtonsoft.Json` via standard NuGet package references.

**log4stash is fully open source, MIT licensed.**

### Features:
* Supports .NET 10, .NET Framework 4.7.2+, and .NET Standard 2.0
* Easy installation and setup via [Nuget](https://nuget.org/packages/log4stash/)
* Multiple Elasticsearch nodes - requests are spread across the configured servers (see [Multiple servers][multiple-servers]).
* Ability to analyze the log event before sending it to ElasticSearch using built-in filters and custom filters similar to [logstash](http://logstash.net/docs/1.4.2/).

### Breaking Changes:
Navigate to breaking changes page [here](https://github.com/urielha/log4stash/blob/master/docs/breaking.md). See also [Version notes](https://github.com/urielha/log4stash/blob/master/docs/version_notes.md) page.

### Filters:
* [**Add**][docs-filters-add] - add new key and value to the event.
* [**Remove**][docs-filters-remove] - remove key from the event.
* [**Rename**][docs-filters-rename] - rename key to another name.
* [**Kv**][docs-filters-kv] - extract key-value pairs from a value (default: `Message`), similar to logstash's kv filter.
* [**Grok**][docs-filters-grok] - parse a value (default: `Message`) using regex and built-in patterns, similar to logstash's grok filter.
* [**ConvertToArray**][docs-filters-convert-to-array] - split a string into an array by the given separators.
* [**Json**][docs-filters-json] - convert a JSON string into an object, so Elasticsearch indexes it as an object.
* [**Convert**][docs-filters-convert] - convert values: `ToString`, `ToLower`, `ToUpper`, `ToInt` and `ToArray`.
* [**Xml**][docs-filters-xml] - convert an XML string into an object.

Some filter values support [smart formatting][smart-formatting] (`%{FieldName}`).

#### Custom filter:
To add your own filters you just need to implement the interface IElasticAppenderFilter on your assembly and configure it on the log4net configuration file.

<!-- ### Usage:
Please see the [DOCUMENTATION](https://github.com/urielha/log4stash/wiki/0-Documentation) Wiki page to begin logging errors to ElasticSearch! -->

### Issues:
I do my best to reply to issues or questions ASAP. Please use the [ISSUES](https://github.com/urielha/log4stash/issues) page to submit questions or errors.

### Configuration Examples:

Almost all the parameters are optional. For defaults and the full list of options see [docs/Configuration.md][docs-configuration].

##### Simple configuration:
```xml
<appender name="ElasticSearchAppender" type="log4stash.ElasticSearchAppender, log4stash">
    <Server>localhost</Server>
    <Port>9200</Port>
    <ElasticFilters>
      <!-- example of using filter with default parameters -->
      <kv /> 
    </ElasticFilters>
</appender>
```

##### Multiple servers:
To spread requests across several Elasticsearch nodes, list them under `<Servers>`. `Path` is optional (useful behind a reverse proxy).
```xml
<appender name="ElasticSearchAppender" type="log4stash.ElasticSearchAppender, log4stash">
    <Servers>
      <Server>
        <Address>es-node-1</Address>
        <Port>9200</Port>
      </Server>
      <Server>
        <Address>es-node-2</Address>
        <Port>9200</Port>
        <Path>/es</Path>
      </Server>
    </Servers>
</appender>
```

* A server is picked per request from the configured list. This spreads the load, but it is not failover: a failed request is not retried on another node.
* `Ssl`, `AllowSelfSignedServerCert`, `ElasticSearchTimeout` and `AuthenticationMethod` apply to all servers.
* `<Server>`/`<Port>`/`<Path>` can be combined with `<Servers>`; the single server is added to the list. Re-running `ActivateOptions()` (e.g. on reconfiguration) replaces that entry instead of duplicating it.

##### Full configuration:
See [docs/Configuration.md][docs-configuration] for an example with all the options: index naming, bulk settings, SSL, authentication (Basic, AWS, API key), templates and filters.

Filters run in the order they appear in the configuration.

### Templates:
To get to know the [ElasticSearch templates](https://www.elastic.co/guide/en/elasticsearch/reference/current/indices-templates.html) follow the link.

To configure composable index templates (`/_index_template/<name>`), enable `<UseIndexTemplate>true</UseIndexTemplate>` in the `<Template>` element:

```xml
<Template>
	<Name>templateName</Name>
	<FileName>template.composable.json</FileName>
	<UseIndexTemplate>true</UseIndexTemplate>
</Template>
```

For backwards compatibility, `UseIndexTemplate` defaults to `false`, which targets the legacy `/_template` endpoint (deprecated in Elasticsearch 8 and removed in Elasticsearch 9). Elasticsearch 8 and 9 users should set `<UseIndexTemplate>true</UseIndexTemplate>`.

When `<UseIndexTemplate>true</UseIndexTemplate>` is enabled, the template JSON file must use Elasticsearch's composable index template format (`index_patterns` plus a `template` block containing `settings`/`mappings`). See [template.composable.json](https://github.com/urielha/log4stash/blob/master/src/log4stash.IntegrationTests/template.composable.json) for a working example.

Legacy sample templates can be found in [log-index-spec.json](https://github.com/urielha/log4stash/blob/master/scripts/log-index-spec.json) and, with dynamic mappings, in [template.json](https://github.com/urielha/log4stash/blob/master/src/log4stash.IntegrationTests/template.json).

You can follow the link to read more about [dynamic mappings](https://www.elastic.co/guide/en/elasticsearch/reference/current/default-mapping.html).

### License:
[MIT License](https://github.com/urielha/log4stash/blob/master/LICENSE)

### Thanks:

Thanks to [@eran-gil](https://github.com/eran-gil) for helping me updating this package to support newer versions of ES, creating continous deployment and fixing issues.

Thanks to [@jptoto](https://github.com/jptoto) for the idea and the first working ElasticAppender.
Many thanks to [@mpdreamz](https://github.com/Mpdreamz) and the team for their great work on the NEST library!
The inspiration to the filters and style had taken from [elasticsearch/logstash](https://github.com/elasticsearch/logstash) project.

### Running Tests:

Unit tests and the Elasticsearch 8 / 9 integration test matrix can be run via Docker Compose using [`scripts/run-tests.sh`](https://github.com/urielha/log4stash/blob/master/scripts/run-tests.sh), with no local .NET SDK required:

```bash
# Unit tests (with optional Coverlet coverage)
./scripts/run-tests.sh unit [--coverage] [--coverage-out <dir>]

# Integration tests against Elasticsearch 8 or 9 (plain HTTP + secured HTTPS/Basic/ApiKey)
./scripts/run-tests.sh integration [8.19.26|9.5.7] [--coverage] [--coverage-out <dir>]

# Full suite (unit + ES 8.19.26 + ES 9.5.7) with merged coverage
./scripts/run-tests.sh all [--coverage] [--coverage-out <dir>]

# Pack NuGet (.nupkg + .snupkg) and verify contents
./scripts/run-tests.sh pack
```

### Build status:

CI runs on GitHub Actions ([.github/workflows/ci.yml](https://github.com/urielha/log4stash/blob/master/.github/workflows/ci.yml)), running unit tests, NuGet packaging verification, and integration tests against Elasticsearch 8 (`8.19.26`) and 9 (`9.5.7`).
Historically, CI ran on Azure DevOps against ElasticSearch 5, 6, and 7; support for lower ElasticSearch versions is no longer maintained.

[GitHubActionsImg]:https://github.com/urielha/log4stash/actions/workflows/ci.yml/badge.svg?branch=master

[github-actions]:https://github.com/urielha/log4stash/actions/workflows/ci.yml
[NuGetVersionImg]:https://img.shields.io/nuget/v/log4stash
[NuGetDownloadsImg]:https://img.shields.io/nuget/dt/log4stash
[nuget]:https://www.nuget.org/packages/log4stash
[LicenseImg]:https://img.shields.io/github/license/urielha/log4stash
[license]:https://github.com/urielha/log4stash/blob/master/LICENSE

[docs-configuration]:https://github.com/urielha/log4stash/blob/master/docs/Configuration.md
[smart-formatting]:https://github.com/urielha/log4stash/blob/master/docs/SmartFormatting.md
[filters-section]:https://github.com/urielha/log4stash#filters
[multiple-servers]:https://github.com/urielha/log4stash#multiple-servers

[docs-filters-add]:https://github.com/urielha/log4stash/blob/master/docs/Filters/Add.md
[docs-filters-remove]:https://github.com/urielha/log4stash/blob/master/docs/Filters/Remove.md
[docs-filters-rename]:https://github.com/urielha/log4stash/blob/master/docs/Filters/Rename.md
[docs-filters-kv]:https://github.com/urielha/log4stash/blob/master/docs/Filters/Kv.md
[docs-filters-grok]:https://github.com/urielha/log4stash/blob/master/docs/Filters/Grok.md
[docs-filters-json]:https://github.com/urielha/log4stash/blob/master/docs/Filters/Json.md
[docs-filters-xml]:https://github.com/urielha/log4stash/blob/master/docs/Filters/Xml.md
[docs-filters-convert]:https://github.com/urielha/log4stash/blob/master/docs/Filters/Convert.md
[docs-filters-convert-to-array]:https://github.com/urielha/log4stash/blob/master/docs/Filters/Convert.md#converttoarray

[erangil2]:https://github.com/erangil2
[ignasv]:https://github.com/ignasv
[mfpalladino]:https://github.com/mfpalladino
