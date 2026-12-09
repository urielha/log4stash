
Breaking changes
=====================
<!-- ---
layout: docs
title: Breaking Changes
description: List of breaking changes
redirect_from: "/breaking/"
--- -->

### __Upgrading to 4.0.0__

> **XML configuration:** No `log4net` XML configuration changes are required when upgrading from `3.x` to `4.0.0`.

* **Target Frameworks:** Dropped `net452`. `log4stash` now multi-targets `netstandard2.0`, `net472`, and `net10.0`.
  * `.NET Framework` consumers require `.NET Framework 4.7.2` minimum (`.NET Framework 4.8` recommended). Note that `HttpClientHandler` on `.NET Framework` does not support `PooledConnectionLifetime` (unlike `SocketsHttpHandler` on `.NET 10`).
* **`log4net` upgraded `2.x` → `3.6.0`:** See the [Apache log4net 3.0 release notes](https://logging.apache.org/log4net/release/release-notes.html) for log4net 3.x migration details.
* **`ILRepack` removed:** `Newtonsoft.Json` (`>= 13.0.4`) is now a standard NuGet dependency rather than being IL-merged into `log4stash.dll`. `.NET Framework` applications referencing a different `Newtonsoft.Json` version may need an assembly binding redirect (or `AutoGenerateBindingRedirects`).
* **`AllowSelfSignedServerCert` scoping:** TLS self-signed certificate validation is now scoped per `WebElasticClient` HTTP handler instead of mutating process-wide `ServicePointManager.ServerCertificateValidationCallback` or `ServicePointManager.Expect100Continue`.
* **Basic authentication encoding:** `BasicAuthenticationMethod` now encodes credentials using UTF-8 (RFC 7617) instead of ASCII.
* **Public C# API changes** (verified against `3.0.4` via `EnablePackageValidation`):
  * Removed `RestSharp` dependency and the `log4stash.ElasticClient.RestSharp` namespace (`IRestClientFactory`, `RestSharpClientFactory`).
  * Replaced `RestSharp.Authenticators.IAuthenticator` with `log4stash.Authentication.IAuthenticationMethod` (`void Authenticate(HttpRequestMessage request, string body)`), updating:
    * `BasicAuthenticationMethod`, `ApiKeyAuthenticationMethod`, `AwsAuthenticationMethod`, and `AuthenticationMethodChooser` (`Authenticate` and `AddFilter`)
    * `IAuthenticationMethodChooser` (`AddFilter(IAuthenticationMethod)`, plus added `AddApiKey(ApiKeyAuthenticationMethod)`)
    * `IElasticsearchClient.AuthenticationMethod` and `AbstractWebElasticClient.AuthenticationMethod`
    * `AbstractWebElasticClient` protected constructor
    * `IElasticClientFactory.CreateClient(...)` and `WebElasticClientFactory.CreateClient(...)`
    * `WebElasticClient` public 6-parameter constructor
  * Removed `log4stash.Authentication.RequestData` and `BasicAuthenticationMethod.CreateAuthenticationHeader(RequestData)`.
  * Made internal HTTP pipeline types `internal`: `IRequestFactory`, `RequestFactory`, `IResponseValidator`, `ResponseValidator`, and the 9-parameter `WebElasticClient` constructor (and removed `IIndexTemplateRequestFactory`, consolidating `CreatePutIndexTemplateRequest` into internal `IRequestFactory`).
  * Removed `IIndexTemplateClient` and consolidated `PutIndexTemplateRaw(string, string)` along with a new `PutIndexTemplateRawAsync(string, string)` directly onto `IElasticsearchClient` (both are now `abstract` on `AbstractWebElasticClient`).
  * Removed `Aws4SignerBase.CanonicalRequestHashAlgorithm` (replaced internally with thread-safe per-call SHA-256 hashing).
  * Added `int WaitTimeout { get; set; }` to `log4stash.Timing.IIndexingTimer` (custom `IIndexingTimer` implementations must implement `WaitTimeout`).

#### Custom `IAuthenticationMethod` (before / after)
```csharp
// Before (3.x — RestSharp)
public class CustomAuth : RestSharp.Authenticators.IAuthenticator
{
    public void Authenticate(IRestClient client, IRestRequest request)
    {
        request.AddHeader("X-Custom-Token", "secret");
    }
}

// After (4.0 — System.Net.Http)
public class CustomAuth : log4stash.Authentication.IAuthenticationMethod
{
    public void Authenticate(HttpRequestMessage request, string body)
    {
        request.Headers.TryAddWithoutValidation("X-Custom-Token", "secret");
    }
}
```

#### Programmatic `WebElasticClient` construction (before / after)
```csharp
// Before (3.x)
RestSharp.Authenticators.IAuthenticator auth = new BasicAuthenticationMethod { Username = "u", Password = "p" };
var client = new WebElasticClient(servers, 10000, ssl: true, allowSelfSignedServerCert: false, eventWriter, auth);

// After (4.0)
IAuthenticationMethod auth = new BasicAuthenticationMethod { Username = "u", Password = "p" };
var client = new WebElasticClient(servers, 10000, ssl: true, allowSelfSignedServerCert: false, eventWriter, auth);
```


### __Upgrading to 3.0.0__
* BasicAuthUsername and BasicAuthPassword no longer exists as parameters and now needs to be configured through an authentication method.
* DocumentIdSource no longer exists as a parameter and now needs to be configured through IndexOperationParams
* Stopped support of .net 4.0


### __Upgrading to 2.0.4__ 
BasicAuthUsername and BasicAuthPassword moved under AuthenticationMethod.

Old configuration:
```xml
<BasicAuthUsername>username</BasicAuthUsername>
<BasicAuthPassword>password</BasicAuthPassword>
```

Moved into *AuthenticationMethod*
```xml
<AuthenticationMethod>
    <!--For basic authentication purposes-->
    <Basic>
        <Username>Username</Username>
        <Password>Password</Password>
    </Basic>
    <!--For AWS ElasticSearch service-->
    <Aws>
        <Aws4SignerSecretKey>Secret</Aws4SignerSecretKey>
        <Aws4SignerAccessKey>AccessKey</Aws4SignerAccessKey>
        <Aws4SignerRegion>Region</Aws4SignerRegion>
    </Aws>
</AuthenticationMethod>
```

### __Upgrading to 2.0.0__ 
The namespace has been changed from _log4net.ElasticSearch_ to _log4stash_ 
So you need to change the *type* attribute in the config file:

Old configuration:
```xml
<appender name="ElasticSearchAppender" type="log4net.ElasticSearch.ElasticSearchAppender, log4stash">
 <!-- ... -->
</appender>
```

New:
```xml
<appender name="ElasticSearchAppender" type="log4stash.ElasticSearchAppender, log4stash">
 <!-- ... -->
</appender>
```

### __Upgrading to 1.0.0__ 
The definition of IElasticAppenderFilter has been changed, PrepareEvent has only one parameter and PrepareConfiguration's parameter type has changed to IElasticsearchClient.


## see also 
* [Version notes](https://github.com/urielha/log4stash/blob/master/docs/version_notes.md)

