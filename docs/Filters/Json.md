Filters - Json
=====================

Parses a field that contains a JSON string, so Elasticsearch indexes it as an object instead of a plain string.

Configuration example:

```xml
<ElasticFilters>
    <Json>
        <!-- all optional -->
        <SourceKey>JsonRaw</SourceKey>
        <FlattenJson>false</FlattenJson>
        <Separator>_</Separator>
    </Json>
</ElasticFilters>
```

The JSON string is usually added through a log4net property, e.g. `LogicalThreadContext.Properties["JsonRaw"] = json;`.

### Properties:

#### SourceKey
The field that holds the JSON string. Default: `JsonRaw`.<br/>
You can use [smart formatting][smart-formatting] here.

#### FlattenJson
* `false` (default) - the field's value is replaced with the parsed object.
* `true` - every leaf value is added as a top-level field, named by its path joined with `Separator`. The source field is left as is.

Example: with `FlattenJson` set to `true`, `{"user": {"name": "john", "roles": ["a", "b"]}}` adds `user_name = john`, `user_roles_0 = a` and `user_roles_1 = b`.

#### Separator
Joins the path parts of flattened field names. Only used when `FlattenJson` is `true`. Default: `_`.

### Notes
* If the field is missing or isn't a string, the filter does nothing.
* If the value isn't valid JSON, or a flattened field name already exists on the event, an exception is thrown and **the event is dropped**. log4net reports the error to its internal debug output.

[smart-formatting]:https://github.com/urielha/log4stash/blob/master/docs/SmartFormatting.md
