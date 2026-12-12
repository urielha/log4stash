Filters - Kv
=====================

Extracts key/value pairs from a string field (by default `Message`) and adds each pair as a field on the log event. Similar to logstash's [kv filter](https://www.elastic.co/guide/en/logstash/current/plugins-filters-kv.html).

Configuration example:

```xml
<ElasticFilters>
    <Kv>
        <!-- all optional -->
        <SourceKey>Message</SourceKey>
        <ValueSplit>=:</ValueSplit>
        <FieldSplit> ,</FieldSplit>
        <TrimKey></TrimKey>
        <TrimValue></TrimValue>
        <Recursive>false</Recursive>
    </Kv>
</ElasticFilters>
```

Example: the message `user=john action:login ip=10.0.0.1` adds the fields `user`, `action` and `ip`.

Values can be wrapped in `"..."`, `'...'`, `(...)` or `[...]` to include spaces or separators, e.g. `msg="hello world"`.

### Properties:

#### SourceKey
The field to parse. Default: `Message`.

#### ValueSplit
Characters that separate a key from its value. Each character is a separator on its own. Default: `=:`.

#### FieldSplit
Characters that separate one pair from the next. Each character is a separator on its own. Default: space and comma.

#### TrimKey / TrimValue
Characters to trim from the start and end of every key / value. Default: empty (no trimming).

#### Recursive
If `true`, each value is parsed again for nested key/value pairs; when any are found the value becomes an object. Default: `false`.

If a key already exists on the event, the existing value and the new one are combined into an array.
