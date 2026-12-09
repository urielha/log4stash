using System.Net.Http;
using log4stash.ErrorHandling;

namespace log4stash.Authentication
{
    public class AuthenticationMethodChooser : IAuthenticationMethodChooser
    {
        private readonly IExternalEventWriter _eventWriter;
        private IAuthenticationMethod _innerMethod;

        public AuthenticationMethodChooser() : this(new LogLogEventWriter())
        {
        }

        public AuthenticationMethodChooser(IExternalEventWriter eventWriter)
        {
            _eventWriter = eventWriter;
        }

        public void AddFilter(IAuthenticationMethod method)
        {
            _innerMethod = method;
        }

        #region Helpers for common authentication methods

        public void AddBasic(BasicAuthenticationMethod method)
        {
            AddFilter(method);
        }

        public void AddAws(AwsAuthenticationMethod method)
        {
            method.EventWriter = _eventWriter;
            AddFilter(method);
        }

        public void AddApiKey(ApiKeyAuthenticationMethod method)
        {
            AddFilter(method);
        }

        #endregion

        public void Authenticate(HttpRequestMessage request, string body)
        {
            if (_innerMethod == null)
            {
                return;
            }
            _innerMethod.Authenticate(request, body);
        }
    }
}
