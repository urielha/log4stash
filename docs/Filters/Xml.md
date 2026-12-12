Filters - Xml
=====================

Parses a field that contains an XML string, so Elasticsearch indexes it as an object instead of a plain string.

The XML is converted to JSON with Newtonsoft.Json's [`SerializeXmlNode`](https://www.newtonsoft.com/json/help/html/ConvertingJSONandXML.htm) (attributes become `@name` properties) and then processed like the [Json filter](https://github.com/urielha/log4stash/blob/master/docs/Filters/Json.md).

Configuration example:

```xml
<ElasticFilters>
    <Xml>
        <!-- all optional -->
        <SourceKey>XmlRaw</SourceKey>
        <FlattenXml>false</FlattenXml>
        <Separator>_</Separator>
    </Xml>
</ElasticFilters>
```

### Properties:

#### SourceKey
The field that holds the XML string. Default: `XmlRaw`.<br/>
You can use [smart formatting][smart-formatting] here.

#### FlattenXml
Same as the Json filter's [FlattenJson](https://github.com/urielha/log4stash/blob/master/docs/Filters/Json.md#flattenjson). Default: `false`.

#### Separator
Joins the path parts of flattened field names. Only used when `FlattenXml` is `true`. Default: `_`.

### Notes
* If the field is missing or isn't a string, the filter does nothing.
* If the value isn't valid XML, an exception is thrown and **the event is dropped**. log4net reports the error to its internal debug output.

[smart-formatting]:https://github.com/urielha/log4stash/blob/master/docs/SmartFormatting.md
