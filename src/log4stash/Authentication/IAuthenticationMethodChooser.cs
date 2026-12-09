namespace log4stash.Authentication
{
    public interface IAuthenticationMethodChooser : IAuthenticationMethod
    {
        void AddFilter(IAuthenticationMethod method);
        void AddBasic(BasicAuthenticationMethod method);
        void AddAws(AwsAuthenticationMethod method);
        void AddApiKey(ApiKeyAuthenticationMethod method);
    }
}
