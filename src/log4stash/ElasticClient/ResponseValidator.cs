using System;
using System.Text;
using Newtonsoft.Json;

namespace log4stash.ElasticClient
{
    internal class ResponseValidator : IResponseValidator
    {
        public void ValidateResponse(ElasticResponse response)
        {
            CheckResponse(response);
        }

        private static void CheckResponse(ElasticResponse response)
        {
            var errString = GetResponseErrorIfAny(response);
            if (string.IsNullOrEmpty(errString))
            {
                return;
            }

            throw new InvalidOperationException(
                string.Format("Some error occurred while sending request to ElasticSearch.{0}{1}",
                    Environment.NewLine, errString));
        }

        private static string GetResponseErrorIfAny(ElasticResponse response)
        {
            if (response == null)
            {
                return "Got null response";
            }

            // Handle request errors
            if ((int)response.StatusCode < 200 || (int)response.StatusCode >= 300)
            {
                var err = new StringBuilder();
                err.AppendFormat("Got non ok status code: {0}.", response.StatusCode);
                err.AppendLine(response.Content);
                return err.ToString();
            }

            // Handle index error
            try
            {
                var jsonResponse = JsonConvert.DeserializeObject<PartialElasticResponse>(response.Content);
                if (jsonResponse != null && jsonResponse.Errors)
                {
                    return response.Content;
                }
            }
            catch (JsonReaderException)
            {
                return string.Format("Can't parse Elastic response: {0}", response.Content);
            }

            return null;
        }
    }
}
