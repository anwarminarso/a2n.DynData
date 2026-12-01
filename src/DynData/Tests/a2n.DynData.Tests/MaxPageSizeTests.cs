using Xunit;

namespace a2n.DynData.Tests
{
    /// <summary>
    /// DynDataOptions.MaxPageSize is opt-in. With the option set (10 here), no request gets more
    /// rows than that; requests that ask for less are not touched.
    /// The default (no limit) is covered by the paging and datatable contract tests.
    /// </summary>
    public class MaxPageSizeTests : IClassFixture<MaxPageSizeFixture>
    {
        private const int Max = MaxPageSizeFixture.MaxPageSize;

        private readonly HttpClient client;

        public MaxPageSizeTests(MaxPageSizeFixture fixture)
        {
            client = fixture.Client;
        }

        [Theory]
        [InlineData(ApiFixture.Table, 100000)]
        [InlineData(ApiFixture.Table, 20)]
        [InlineData(ApiFixture.Table, 0)]
        [InlineData(ApiFixture.Table, -1)]
        [InlineData(ApiFixture.Template, 100000)]
        [InlineData(ApiFixture.Template, 0)]
        [InlineData(ApiFixture.Auth, 100000)]
        [InlineData(ApiFixture.Auth, 0)]
        public async Task List_PageSizeAboveTheLimit_IsReducedToTheLimit(string controller, int pageSize)
        {
            var page = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new { pageSize, pageIndex = 1 }).OkJsonAsync();

            Assert.Equal(Max, page.Value<int>("pageSize"));
            Assert.Equal(6, page.Value<int>("totalPages"));
            Assert.Equal(57, page.Value<int>("totalRows"));
            Assert.Equal(Enumerable.Range(11, Max), page["items"].Ids("ProductId"));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task List_PageSizeBelowTheLimit_IsKept(string controller)
        {
            var page = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new { pageSize = 4 }).OkJsonAsync();

            Assert.Equal(4, page.Value<int>("pageSize"));
            Assert.Equal(new[] { 1, 2, 3, 4 }, page["items"].Ids("ProductId"));
        }

        [Theory]
        [InlineData(ApiFixture.Table, "?pageSize=100000")]
        [InlineData(ApiFixture.Table, "")]
        [InlineData(ApiFixture.Template, "?pageSize=100000")]
        [InlineData(ApiFixture.Template, "")]
        [InlineData(ApiFixture.Auth, "?pageSize=100000")]
        [InlineData(ApiFixture.Auth, "")]
        public async Task DropDown_PageSizeAboveTheLimit_IsReducedToTheLimit(string controller, string query)
        {
            var page = await client.GetAsync($"/dyndata/{controller}/Product/dropdown{query}").OkJsonAsync();

            Assert.Equal(Max, page.Value<int>("pageSize"));
            Assert.Equal(Enumerable.Range(1, Max), page["items"].Ids("ProductId"));
        }

        [Theory]
        [InlineData(ApiFixture.Table, "-1")]
        [InlineData(ApiFixture.Table, "50000")]
        [InlineData(ApiFixture.Table, "0")]
        [InlineData(ApiFixture.Template, "-1")]
        [InlineData(ApiFixture.Template, "50000")]
        [InlineData(ApiFixture.Template, "0")]
        [InlineData(ApiFixture.Auth, "-1")]
        [InlineData(ApiFixture.Auth, "50000")]
        [InlineData(ApiFixture.Auth, "0")]
        public async Task DataTable_LengthAboveTheLimit_IsReducedToTheLimit(string controller, string length)
        {
            var response = await client.PostFormAsync($"/dyndata/{controller}/Product/datatable", ("start", "0"), ("length", length)).OkJsonAsync();

            Assert.Equal(57, response.Value<int>("recordsTotal"));
            Assert.Equal(Enumerable.Range(1, Max), response["data"].Ids("ProductId"));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task DataTable_LengthBelowTheLimit_IsKept(string controller)
        {
            var response = await client.PostFormAsync($"/dyndata/{controller}/Product/datatable", ("start", "8"), ("length", "4")).OkJsonAsync();

            Assert.Equal(new[] { 9, 10, 11, 12 }, response["data"].Ids("ProductId"));
        }

        // Export has no paging, so the limit does not apply to it.
        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Export_IsNotLimited(string controller)
        {
            var response = await client.PostJsonAsync($"/dyndata/{controller}/Product/export", new { format = "csv" });
            var lines = (await response.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);

            Assert.Equal(1 + 57, lines.Length);
        }
    }
}
