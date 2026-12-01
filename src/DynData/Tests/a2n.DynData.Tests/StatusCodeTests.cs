using System.Net;
using Xunit;

namespace a2n.DynData.Tests
{
    /// <summary>
    /// 401 without credentials, 404 for a view that does not exist and, on the controller with
    /// IDynDataAPIAuth, 403 when IsAllowed says no.
    /// </summary>
    [Collection(ReadOnlyApiCollection.Name)]
    public class StatusCodeTests
    {
        private readonly ApiFixture fixture;

        public StatusCodeTests(ApiFixture fixture)
        {
            this.fixture = fixture;
        }

        /// <summary>Every endpoint that takes a view name: method, path below the view, body kind.</summary>
        public static IEnumerable<object[]> ViewEndpoints()
        {
            foreach (var controller in new[] { ApiFixture.Table, ApiFixture.Template, ApiFixture.Auth })
            {
                yield return new object[] { controller, "POST", "list", "json" };
                yield return new object[] { controller, "GET", "dropdown", null };
                yield return new object[] { controller, "POST", "datatable", "form" };
                yield return new object[] { controller, "POST", "datatable/export", "form" };
                yield return new object[] { controller, "POST", "export", "json" };
                yield return new object[] { controller, "POST", "read", "json" };
                yield return new object[] { controller, "POST", "create", "json" };
                yield return new object[] { controller, "POST", "update", "json" };
                yield return new object[] { controller, "POST", "delete", "json" };
                yield return new object[] { controller, "GET", "metadata", null };
                yield return new object[] { controller, "POST", "metadata", null };
                yield return new object[] { controller, "GET", "metadataQB", null };
                yield return new object[] { controller, "POST", "metadataQB", null };
            }
        }

        public static IEnumerable<object[]> AuthViewEndpoints()
        {
            return ViewEndpoints().Where(e => (string)e[0] == ApiFixture.Auth);
        }

        private static Task<HttpResponseMessage> SendAsync(HttpClient client, string controller, string view, string method, string action, string body)
        {
            var url = $"/dyndata/{controller}/{view}/{action}";
            if (method == "GET")
                return client.GetAsync(url);
            switch (body)
            {
                case "json":
                    // a key that matches nothing, so no endpoint changes data
                    return client.PostJsonAsync(url, "{\"SupplierId\":-1}");
                case "form":
                    return client.PostFormAsync(url);
                default:
                    return client.PostAsync(url, null);
            }
        }

        [Theory]
        [MemberData(nameof(ViewEndpoints))]
        public async Task WithoutCredentials_Returns401(string controller, string method, string action, string body)
        {
            var response = await SendAsync(fixture.AnonymousClient, controller, "Supplier", method, action, body);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task ViewNames_WithoutCredentials_Returns401(string controller)
        {
            var response = await fixture.AnonymousClient.GetAsync($"/dyndata/{controller}/viewNames");

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        [Theory]
        [MemberData(nameof(ViewEndpoints))]
        public async Task UnknownView_Returns404(string controller, string method, string action, string body)
        {
            var response = await SendAsync(fixture.Client, controller, "NoSuchView", method, action, body);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Theory]
        [MemberData(nameof(AuthViewEndpoints))]
        public async Task DeniedView_Returns403(string controller, string method, string action, string body)
        {
            var response = await SendAsync(fixture.Client, controller, TestApiAuth.DeniedView, method, action, body);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            // a plain 403, not a redirect to a login page
            Assert.Null(response.Headers.Location);
        }

        // The permission check comes first, so a caller without access cannot find out which
        // view names exist.
        [Theory]
        [MemberData(nameof(AuthViewEndpoints))]
        public async Task DeniedViewThatDoesNotExist_Returns403(string controller, string method, string action, string body)
        {
            var response = await SendAsync(fixture.Client, controller, TestApiAuth.DeniedUnknownView, method, action, body);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        [Fact]
        public async Task Denied_IsDecidedPerMethod()
        {
            var delete = await fixture.Client.PostJsonAsync($"/dyndata/{ApiFixture.Auth}/Category/delete", new { CategoryId = 1 });
            var list = await fixture.Client.PostJsonAsync($"/dyndata/{ApiFixture.Auth}/Category/list", "{}");

            Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            Assert.Equal(TestDbContext.CategoryCount, fixture.WithDb(db => db.Categories.Count()));
        }

        [Theory]
        [InlineData(ApiFixture.Table)]
        [InlineData(ApiFixture.Template)]
        public async Task ControllersWithoutApiAuth_AllowEveryView(string controller)
        {
            var response = await fixture.Client.PostJsonAsync($"/dyndata/{controller}/{TestApiAuth.DeniedView}/list", "{}");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }
}
