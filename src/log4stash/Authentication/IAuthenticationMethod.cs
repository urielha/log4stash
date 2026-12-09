using System.Net.Http;

namespace log4stash.Authentication
{
    public interface IAuthenticationMethod
    {
        void Authenticate(HttpRequestMessage request, string body);
    }
}
