namespace log4stash.ElasticClient
{
    internal interface IResponseValidator
    {
        void ValidateResponse(ElasticResponse response);
    }
}
