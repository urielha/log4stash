using System;
using System.Net;
using FluentAssertions;
using log4stash.ElasticClient;
using NUnit.Framework;
using RestSharp;

namespace log4stash.UnitTests
{
    [TestFixture]
    public class ResponseValidatorTests
    {
        private ResponseValidator _validator;

        [SetUp]
        public void Setup()
        {
            _validator = new ResponseValidator();
        }

        [Test]
        public void ValidateResponse_NullResponse_ThrowsInvalidOperationException()
        {
            Action act = () => _validator.ValidateResponse(null);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*Got null response*");
        }

        [Test]
        public void ValidateResponse_WithErrorException_ThrowsInvalidOperationException()
        {
            var response = new RestResponse
            {
                StatusCode = HttpStatusCode.OK,
                ErrorException = new TimeoutException("Connection timed out")
            };

            Action act = () => _validator.ValidateResponse(response);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*Connection timed out*");
        }

        [TestCase(HttpStatusCode.BadRequest)]
        [TestCase(HttpStatusCode.Unauthorized)]
        [TestCase(HttpStatusCode.Forbidden)]
        [TestCase(HttpStatusCode.NotFound)]
        [TestCase(HttpStatusCode.InternalServerError)]
        [TestCase(HttpStatusCode.ServiceUnavailable)]
        [TestCase(HttpStatusCode.GatewayTimeout)]
        public void ValidateResponse_Non2xxStatusCode_ThrowsInvalidOperationException(HttpStatusCode statusCode)
        {
            var response = new RestResponse
            {
                StatusCode = statusCode,
                Content = "error body"
            };

            Action act = () => _validator.ValidateResponse(response);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage($"*Got non ok status code: {statusCode}*");
        }

        [TestCase(HttpStatusCode.OK)]
        [TestCase(HttpStatusCode.Created)]
        public void ValidateResponse_2xxWithNoErrors_Succeeds(HttpStatusCode statusCode)
        {
            var response = new RestResponse
            {
                StatusCode = statusCode,
                Content = "{\"took\":5,\"errors\":false,\"items\":[]}"
            };

            Action act = () => _validator.ValidateResponse(response);

            act.Should().NotThrow();
        }

        [Test]
        public void ValidateResponse_2xxWithErrorsTrue_ThrowsInvalidOperationException()
        {
            const string content = "{\"took\":5,\"errors\":true,\"items\":[{\"index\":{\"status\":400}}]}";
            var response = new RestResponse
            {
                StatusCode = HttpStatusCode.OK,
                Content = content
            };

            Action act = () => _validator.ValidateResponse(response);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage($"*{content}*");
        }

        [Test]
        public void ValidateResponse_2xxWithInvalidJson_ThrowsInvalidOperationException()
        {
            var response = new RestResponse
            {
                StatusCode = HttpStatusCode.OK,
                Content = "<html>not json</html>"
            };

            Action act = () => _validator.ValidateResponse(response);

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*Can't parse Elastic response*");
        }
    }
}
