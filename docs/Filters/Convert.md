Filters - Convert and ConvertToArray
=====================

## Convert

Converts the values of one or more fields. Several conversions can be listed in one `<Convert>` element; they run in the order they appear.

Configuration example:

```xml
<ElasticFilters>
    <Convert>
        <ToString>shouldBeString</ToString>
        <ToLower>level</ToLower>
        <ToUpper>env</ToUpper>
        <ToInt>durationMs</ToInt>
        <ToArray>
            <SourceKey>someIds</SourceKey>
            <Seperators>, </Seperators>
        </ToArray>
    </Convert>
</ElasticFilters>
```

| Conversion | Result |
|---|---|
| `ToString` | The value as a string. |
| `ToLower` | The value as a lowercase string. |
| `ToUpper` | The value as an uppercase string. |
| `ToInt` | The value as an integer. A value that can't be parsed becomes `0` and a warning is written to log4net's internal debug output. |
| `ToArray` | Splits a string into an array, like [ConvertToArray](#converttoarray) below. |

Each element's value is the field name. You can use [smart formatting][smart-formatting] in it. Fields that don't exist on the event are skipped.

## ConvertToArray

Splits a string field into an array of strings.

Configuration example:

```xml
<ElasticFilters>
    <!-- Converts "1,2, 45 9" into ["1", "2", "45", "9"] -->
    <ConvertToArray>
        <SourceKey>someIds</SourceKey>
        <Seperators>, </Seperators>
    </ConvertToArray>
</ElasticFilters>
```

The items stay strings. To index them as numbers, use an Elasticsearch template mapping.

### Properties:

#### SourceKey
The field to split. Default: `Message`.<br/>
You can use [smart formatting][smart-formatting] here.

#### Seperators
The characters to split on (note the spelling of the element name). Each character is a separator on its own, consecutive separators count as one, and empty items are removed. Default: comma and space.

If the field is missing or isn't a string, the filter does nothing.

[smart-formatting]:https://github.com/urielha/log4stash/blob/master/docs/SmartFormatting.md
