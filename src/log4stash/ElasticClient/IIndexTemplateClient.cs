namespace log4stash
{
    public interface IIndexTemplateClient
    {
        void PutIndexTemplateRaw(string templateName, string rawBody);
    }
}
