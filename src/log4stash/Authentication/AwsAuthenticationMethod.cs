using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using log4stash.Authentication.Aws;
using log4stash.ErrorHandling;

namespace log4stash.Authentication
{
    public class AwsAuthenticationMethod : IAuthenticationMethod
    {
        public string Aws4SignerSecretKey { get; set; }

        public string Aws4SignerAccessKey { get; set; }

        public string Aws4SignerRegion { get; set; }

        public IExternalEventWriter EventWriter { private get; set; }

        public void Authenticate(HttpRequestMessage request, string body)
        {
            var contentHash = Aws4SignerBase.ComputeSha256Hash(Encoding.UTF8.GetBytes(body ?? string.Empty));
            var contentHashString = Aws4SignerBase.ToHexString(contentHash, true);

            var headers = new Dictionary<string, string>
            {
                {Aws4SignerBase.X_Amz_Content_SHA256, contentHashString},
                {"content-type", WebElasticClient.JsonContentType}
            };

            var signer = new Aws4SignerForAuthorizationHeader(EventWriter)
            {
                EndpointUri = request.RequestUri,
                HttpMethod = request.Method.Method,
                Service = "es",
                Region = Aws4SignerRegion
            };

            var authorizationHeaderValue = signer.ComputeSignature(headers,
                "",  // no query parameters
                contentHashString,
                Aws4SignerAccessKey,
                Aws4SignerSecretKey);

            foreach (var header in headers)
            {
                if (header.Key.Equals("host", StringComparison.OrdinalIgnoreCase)
                    || header.Key.Equals("content-length", StringComparison.OrdinalIgnoreCase)
                    || header.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase))
                    continue;

                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            request.Headers.TryAddWithoutValidation("Authorization", authorizationHeaderValue);
        }
    }
}
