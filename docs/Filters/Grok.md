Filters - Grok
=====================

Parses a string field (by default `Message`) with a pattern and adds the named captures as fields on the log event. Similar to logstash's [grok filter](https://www.elastic.co/guide/en/logstash/current/plugins-filters-grok.html).

Configuration example:

```xml
<ElasticFilters>
    <Grok>
        <Pattern>the message is %{WORD:Message} and guid %{UUID:the_guid}</Pattern>

        <!-- optional -->
        <SourceKey>Message</SourceKey>
        <Overwrite>true</Overwrite>
    </Grok>
</ElasticFilters>
```

For the message `the message is Hello and guid 1b2c3d4e-0000-1111-2222-333344445555` the result is `Message = Hello` and `the_guid = 1b2c3d4e-...`.

### Properties:

#### Pattern (required)
A .NET regular expression that can reference built-in patterns:

* `%{PATTERN:name}` - matches `PATTERN` and stores the match in the field `name`.
* `%{PATTERN}` - matches `PATTERN` without a field name.
* Plain .NET named groups such as `(?<name>\d+)` work too.

The built-in patterns are a subset of logstash's [grok-patterns](https://github.com/logstash-plugins/logstash-patterns-core/blob/main/patterns/legacy/grok-patterns), for example `WORD`, `INT`, `NUMBER`, `UUID`, `IP`, `HOSTNAME`, `URI`, `PATH`, `TIMESTAMP_ISO8601`, `LOGLEVEL`, `GREEDYDATA` and `COMBINEDAPACHELOG`. The full list is in [GrokFilter.cs](https://github.com/urielha/log4stash/blob/master/src/log4stash/Filters/GrokFilter.cs).

Note: unnamed groups - `%{PATTERN}` and plain `(...)` - are captured as well and appear as numbered fields (`1`, `2`, ...). Use `(?:...)` for plain groups, and prefer named captures.

#### SourceKey
The field to parse. Default: `Message`.

#### Overwrite
If `true`, a captured value replaces an existing field with the same name. If `false` (default), the existing value and the new one are combined into an array.

### Failed matches
If the pattern doesn't match, the tag `GrokMatchFailed` is added to the event's `@Tags` field. The event is still sent.
