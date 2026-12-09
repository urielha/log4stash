using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;

namespace log4stash.Authentication
{
    public class ApiKeyAuthenticationMethod : IAuthenticationMethod
    {
        public string ApiKeyBase64 { get; set; }
        public string Id { get; set; }
        public string ApiKey { get; set; }

        public void Authenticate(HttpRequestMessage request, string body)
        {
            string authorizationHeaderValue;
            if (!string.IsNullOrWhiteSpace(ApiKeyBase64))
            {
                authorizationHeaderValue = ApiKeyBase64.Trim();
            }
            else
            {
                var rawHeaderValue = string.Format("{0}:{1}", Id, ApiKey);
                authorizationHeaderValue = Convert.ToBase64String(Encoding.UTF8.GetBytes(rawHeaderValue));
            }

            request.Headers.Authorization = new AuthenticationHeaderValue("ApiKey", authorizationHeaderValue);
        }
    }
}
