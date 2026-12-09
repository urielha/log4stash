using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;

namespace log4stash.Authentication
{
    public class BasicAuthenticationMethod : IAuthenticationMethod
    {
        public string Password { get; set; }

        public string Username { get; set; }

        public void Authenticate(HttpRequestMessage request, string body)
        {
            var authInfo = string.Format("{0}:{1}", Username, Password);
            var encodedAuthInfo = Convert.ToBase64String(Encoding.UTF8.GetBytes(authInfo));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", encodedAuthInfo);
        }
    }
}
