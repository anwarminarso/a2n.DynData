using Newtonsoft.Json.Linq;
using Xunit;

namespace a2n.DynData.Tests
{
    /// <summary>
    /// The datatable endpoint (server-side processing of DataTables.js): paging with start and
    /// length, global search, ordering and the two filter formats.
    /// </summary>
    [Collection(ReadOnlyApiCollection.Name)]
    public class DataTableContractTests
    {
        private static readonly string[] ResponseKeys = { "draw", "recordsTotal", "recordsFiltered", "data", "error" };

        private readonly HttpClient client;

        public DataTableContractTests(ApiFixture fixture)
        {
            client = fixture.Client;
        }

        private async Task<JToken> DataTableAsync(string controller, string view, params (string Key, string Value)[] fields)
        {
            var response = await client.PostFormAsync($"/dyndata/{controller}/{view}/datatable", fields).OkJsonAsync();
            Assert.Equal(ResponseKeys, response.Keys());
            Assert.Equal(JTokenType.Null, response["error"].Type);
            return response;
        }

        private static void AssertRows(JToken response, int total, int firstId, int lastId)
        {
            Assert.Equal(total, response.Value<int>("recordsTotal"));
            Assert.Equal(total, response.Value<int>("recordsFiltered"));
            Assert.Equal(Enumerable.Range(firstId, lastId - firstId + 1), response["data"].Ids("ProductId"));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task StartAndLength_SelectThePage_AndDrawIsEchoed(string controller)
        {
            var response = await DataTableAsync(controller, "Product", ("draw", "7"), ("start", "20"), ("length", "10"));

            Assert.Equal(7, response.Value<int>("draw"));
            AssertRows(response, total: 57, firstId: 21, lastId: 30);
            Assert.Equal(new[] { "ProductId", "ProductName", "CategoryId", "UnitPrice", "Discontinued", "CreatedOn", "Category" }, response["data"][0].Keys());
        }

        // No row limit unless DynDataOptions.MaxPageSize is configured: length=-1 is how
        // DataTables.js asks for "All", and it returns every row.
        [Theory]
        [InlineData(ApiFixture.Table, "-1")]
        [InlineData(ApiFixture.Table, "50000")]
        [InlineData(ApiFixture.Template, "-1")]
        [InlineData(ApiFixture.Template, "50000")]
        [InlineData(ApiFixture.Auth, "-1")]
        [InlineData(ApiFixture.Auth, "50000")]
        public async Task LengthAllOrVeryLarge_ReturnsEveryRow(string controller, string length)
        {
            var response = await DataTableAsync(controller, "Product", ("start", "0"), ("length", length));

            AssertRows(response, total: 57, firstId: 1, lastId: 57);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task LengthMissingOrZero_ReturnsFirst20Rows(string controller)
        {
            AssertRows(await DataTableAsync(controller, "Product"), total: 57, firstId: 1, lastId: 20);
            AssertRows(await DataTableAsync(controller, "Product", ("length", "0")), total: 57, firstId: 1, lastId: 20);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task GlobalSearch_MatchesTextColumns_AndBothCountsAreTheFilteredCount(string controller)
        {
            var response = await DataTableAsync(controller, "Product", ("start", "0"), ("length", "4"), ("search[value]", "Product 3"));

            // recordsTotal is the filtered count as well, not the size of the table
            AssertRows(response, total: 10, firstId: 30, lastId: 33);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Order_UsesTheNameOfTheOrderedColumn(string controller)
        {
            var response = await DataTableAsync(controller, "Product",
                ("start", "0"), ("length", "3"),
                ("columns[0][name]", "ProductId"),
                ("columns[1][name]", "ProductName"),
                ("order[0][column]", "1"), ("order[0][dir]", "desc"));

            Assert.Equal(new[] { 57, 56, 55 }, response["data"].Ids("ProductId"));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Order_SeveralColumns_AreAppliedInOrder(string controller)
        {
            var response = await DataTableAsync(controller, "Product",
                ("start", "0"), ("length", "3"),
                ("columns[0][name]", "CategoryId"),
                ("columns[1][name]", "ProductId"),
                ("order[0][column]", "0"), ("order[0][dir]", "desc"),
                ("order[1][column]", "1"), ("order[1][dir]", "asc"));

            Assert.Equal(new[] { 5, 10, 15 }, response["data"].Ids("ProductId"));
        }

        [Theory]
        [InlineData("{\"CategoryId\":\"3\"}", new[] { 3, 8, 13, 18, 23, 28, 33, 38, 43, 48, 53 })]
        [InlineData("{\"ProductId\":\">55\"}", new[] { 56, 57 })]
        [InlineData("{\"ProductId\":\"<=2\"}", new[] { 1, 2 })]
        [InlineData("{\"ProductId\":[\">=10\",\"<12\"]}", new[] { 10, 11 })]
        [InlineData("{\"ProductId\":[\"4\",\"44\"]}", new[] { 4, 44 })]
        [InlineData("{\"ProductName\":\"Product 5%\"}", new[] { 50, 51, 52, 53, 54, 55, 56, 57 })]
        [InlineData("{\"ProductName\":\"%7\"}", new[] { 7, 17, 27, 37, 47, 57 })]
        [InlineData("{\"ProductName\":\"%uct 1%\",\"Discontinued\":\"true\"}", new[] { 10 })]
        [InlineData("{\"NoSuchField\":\"1\",\"ProductId\":\"=9\"}", new[] { 9 })]
        public async Task ExternalFilter_Formats(string externalFilter, int[] expected)
        {
            foreach (var controller in new[] { ApiFixture.Table, ApiFixture.Template, ApiFixture.Auth })
            {
                var response = await DataTableAsync(controller, "Product", ("length", "-1"), ("externalFilter", externalFilter));

                Assert.Equal(expected, response["data"].Ids("ProductId"));
                Assert.Equal(expected.Length, response.Value<int>("recordsFiltered"));
            }
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task ExternalFilterAndGlobalSearch_AreCombinedWithAnd(string controller)
        {
            var response = await DataTableAsync(controller, "Product",
                ("length", "-1"), ("externalFilter", "{\"CategoryId\":\"1\"}"), ("search[value]", "Product 2"));

            Assert.Equal(new[] { 21, 26 }, response["data"].Ids("ProductId"));
        }

        // jsonQB carries the rules of jQuery QueryBuilder
        [Theory]
        [InlineData("{'condition':'AND','rules':[{'id':'ProductId','operator':'less','value':3}]}", new[] { 1, 2 })]
        [InlineData("{'condition':'AND','rules':[{'id':'CategoryId','operator':'equal','value':4},{'id':'ProductId','operator':'greater_or_equal','value':49}]}", new[] { 49, 54 })]
        [InlineData("{'condition':'OR','rules':[{'id':'ProductId','operator':'equal','value':8},{'id':'ProductName','operator':'equal','value':'Product 09'}]}", new[] { 8, 9 })]
        [InlineData("{'condition':'AND','rules':[{'id':'ProductName','operator':'contains','value':'uct 2'},{'id':'Discontinued','operator':'equal','value':true}]}", new[] { 20 })]
        [InlineData("{'condition':'AND','rules':[{'id':'ProductName','operator':'begins_with','value':'Product 5'},{'condition':'OR','rules':[{'id':'ProductId','operator':'less','value':52},{'id':'ProductId','operator':'greater','value':56}]}]}", new[] { 50, 51, 57 })]
        public async Task JsonQB_Formats(string ruleData, int[] expected)
        {
            var jsonQB = "{\"ruleData\":" + ruleData.Replace('\'', '"') + "}";
            foreach (var controller in new[] { ApiFixture.Table, ApiFixture.Template, ApiFixture.Auth })
            {
                var response = await DataTableAsync(controller, "Product", ("length", "-1"), ("jsonQB", jsonQB));

                Assert.Equal(expected, response["data"].Ids("ProductId"));
            }
        }

        [Theory]
        [MemberData(nameof(Controllers.WithTemplate), MemberType = typeof(Controllers))]
        public async Task QueryTemplate_PagesAndSearchesTheProjection(string controller)
        {
            var response = await DataTableAsync(controller, "vProduct", ("start", "2"), ("length", "2"), ("search[value]", "Seafood"));

            Assert.Equal(11, response.Value<int>("recordsFiltered"));
            Assert.Equal(new[] { 15, 20 }, response["data"].Ids("ProductId"));
            Assert.Equal(new[] { "ProductId", "ProductName", "CategoryName", "UnitPrice" }, response["data"][0].Keys());
        }
    }
}
