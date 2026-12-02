using Newtonsoft.Json.Linq;
using Xunit;

namespace a2n.DynData.Tests
{
    /// <summary>
    /// The paging contract of list and dropdown. Applications in production depend on these
    /// responses as they are: a failing test here means the change alters what callers receive.
    /// </summary>
    [Collection(ReadOnlyApiCollection.Name)]
    public class PagingContractTests
    {
        private static readonly string[] PagingKeys = { "items", "pageSize", "pageIndex", "totalPages", "totalRows" };
        private static readonly string[] ProductKeys = { "ProductId", "ProductName", "CategoryId", "UnitPrice", "Discontinued", "CreatedOn", "Category" };

        private readonly HttpClient client;

        public PagingContractTests(ApiFixture fixture)
        {
            client = fixture.Client;
        }

        private static void AssertPage(JToken page, int pageSize, int pageIndex, int totalPages, int totalRows, int firstId, int lastId)
        {
            Assert.Equal(PagingKeys, page.Keys());
            Assert.Equal(pageSize, page.Value<int>("pageSize"));
            Assert.Equal(pageIndex, page.Value<int>("pageIndex"));
            Assert.Equal(totalPages, page.Value<int>("totalPages"));
            Assert.Equal(totalRows, page.Value<int>("totalRows"));
            Assert.Equal(Enumerable.Range(firstId, lastId - firstId + 1), page["items"].Ids("ProductId"));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task List_EmptyRequest_ReturnsFirst20Rows(string controller)
        {
            var page = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", "{}").OkJsonAsync();

            AssertPage(page, pageSize: 20, pageIndex: 0, totalPages: 3, totalRows: 57, firstId: 1, lastId: 20);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task List_Item_HasEveryPropertyOfTheEntityInMemberCasing(string controller)
        {
            var page = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new { pageSize = 7 }).OkJsonAsync();

            var first = page["items"][0];
            Assert.Equal(ProductKeys, first.Keys());
            Assert.Equal(1, first.Value<int>("ProductId"));
            Assert.Equal("Product 01", first.Value<string>("ProductName"));
            Assert.Equal(1, first.Value<int>("CategoryId"));
            Assert.Equal(1.5, first.Value<double>("UnitPrice"));
            Assert.False(first.Value<bool>("Discontinued"));
            Assert.Equal("2024-01-02T00:00:00", first.Value<string>("CreatedOn"));
            // navigation properties are part of the item and are not loaded
            Assert.Equal(JTokenType.Null, first["Category"].Type);
            // a null value is written as null, the property is not left out
            Assert.Equal(JTokenType.Null, page["items"][6]["UnitPrice"].Type);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task List_PageIndexAndPageSize_SelectThePage(string controller)
        {
            var middle = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new { pageIndex = 1, pageSize = 25 }).OkJsonAsync();
            AssertPage(middle, pageSize: 25, pageIndex: 1, totalPages: 3, totalRows: 57, firstId: 26, lastId: 50);

            var last = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new { pageIndex = 2, pageSize = 25 }).OkJsonAsync();
            AssertPage(last, pageSize: 25, pageIndex: 2, totalPages: 3, totalRows: 57, firstId: 51, lastId: 57);
        }

        // No row limit unless DynDataOptions.MaxPageSize is configured: callers that ask for
        // "everything" with a large page size get every row.
        [Theory]
        [InlineData(ApiFixture.Table, 57)]
        [InlineData(ApiFixture.Table, 1000)]
        [InlineData(ApiFixture.Table, 100000)]
        [InlineData(ApiFixture.Template, 100000)]
        [InlineData(ApiFixture.Auth, 100000)]
        public async Task List_LargePageSize_ReturnsEveryRow(string controller, int pageSize)
        {
            var page = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new { pageSize }).OkJsonAsync();

            AssertPage(page, pageSize: pageSize, pageIndex: 0, totalPages: 1, totalRows: 57, firstId: 1, lastId: 57);
        }

        [Theory]
        [InlineData(ApiFixture.Table, 0)]
        [InlineData(ApiFixture.Table, -1)]
        [InlineData(ApiFixture.Template, 0)]
        [InlineData(ApiFixture.Auth, 0)]
        public async Task List_PageSizeZeroOrNegative_FallsBackTo20(string controller, int pageSize)
        {
            var page = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new { pageSize }).OkJsonAsync();

            AssertPage(page, pageSize: 20, pageIndex: 0, totalPages: 3, totalRows: 57, firstId: 1, lastId: 20);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task List_PageIndexOutOfRange_ReturnsTheNearestPage(string controller)
        {
            var beyond = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new { pageIndex = 99 }).OkJsonAsync();
            AssertPage(beyond, pageSize: 20, pageIndex: 2, totalPages: 3, totalRows: 57, firstId: 41, lastId: 57);

            var negative = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new { pageIndex = -3 }).OkJsonAsync();
            AssertPage(negative, pageSize: 20, pageIndex: 0, totalPages: 3, totalRows: 57, firstId: 1, lastId: 20);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task List_OrderBy_SortsBeforePaging(string controller)
        {
            var descending = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new { orderBy = "ProductName", ascending = false, pageSize = 3 }).OkJsonAsync();
            Assert.Equal(new[] { 57, 56, 55 }, descending["items"].Ids("ProductId"));

            // ascending is the default
            var ascending = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new { orderBy = "CategoryId", pageSize = 100 }).OkJsonAsync();
            Assert.Equal(Enumerable.Repeat(1, 12), ascending["items"].Take(12).Select(t => t.Value<int>("CategoryId")));
            Assert.Equal(5, ascending["items"].Last.Value<int>("CategoryId"));
        }

        [Theory]
        [MemberData(nameof(Controllers.WithTemplate), MemberType = typeof(Controllers))]
        public async Task List_QueryTemplate_PagesTheProjection(string controller)
        {
            var page = await client.PostJsonAsync($"/dyndata/{controller}/vProduct/list", new { pageIndex = 1, pageSize = 25 }).OkJsonAsync();

            AssertPage(page, pageSize: 25, pageIndex: 1, totalPages: 3, totalRows: 57, firstId: 26, lastId: 50);
            Assert.Equal(new[] { "ProductId", "ProductName", "CategoryName", "UnitPrice" }, page["items"][0].Keys());
            Assert.Equal("Beverages", page["items"][0].Value<string>("CategoryName"));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task DropDown_WithoutParameters_ReturnsFirst20Rows(string controller)
        {
            var page = await client.GetAsync($"/dyndata/{controller}/Product/dropdown").OkJsonAsync();

            AssertPage(page, pageSize: 20, pageIndex: 0, totalPages: 3, totalRows: 57, firstId: 1, lastId: 20);
            // the whole row is returned, not only the key and label fields
            Assert.Equal(ProductKeys, page["items"][0].Keys());
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task DropDown_PageIndexAndPageSize_SelectThePage(string controller)
        {
            var page = await client.GetAsync($"/dyndata/{controller}/Product/dropdown?keyField=ProductId&labelField=ProductName&pageIndex=2&pageSize=10").OkJsonAsync();

            AssertPage(page, pageSize: 10, pageIndex: 2, totalPages: 6, totalRows: 57, firstId: 21, lastId: 30);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task DropDown_LargePageSize_ReturnsEveryRow(string controller)
        {
            var page = await client.GetAsync($"/dyndata/{controller}/Product/dropdown?pageSize=100000").OkJsonAsync();

            AssertPage(page, pageSize: 100000, pageIndex: 0, totalPages: 1, totalRows: 57, firstId: 1, lastId: 57);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task DropDown_Search_FiltersOnTheLabelField(string controller)
        {
            var page = await client.GetAsync($"/dyndata/{controller}/Product/dropdown?keyField=ProductId&labelField=ProductName&search=Product%204&pageSize=5").OkJsonAsync();

            AssertPage(page, pageSize: 5, pageIndex: 0, totalPages: 2, totalRows: 10, firstId: 40, lastId: 44);
        }

        [Theory]
        [MemberData(nameof(Controllers.WithTemplate), MemberType = typeof(Controllers))]
        public async Task DropDown_QueryTemplate_Search_FiltersOnTheLabelField(string controller)
        {
            var page = await client.GetAsync($"/dyndata/{controller}/vCategory/dropdown?keyField=CategoryId&labelField=CategoryName&search=ea").OkJsonAsync();

            Assert.Equal(PagingKeys, page.Keys());
            Assert.Equal(1, page.Value<int>("totalRows"));
            Assert.Equal(new[] { "CategoryId", "CategoryName" }, page["items"][0].Keys());
            Assert.Equal("Seafood", page["items"][0].Value<string>("CategoryName"));
        }

        // Issue #22: this request answered 500 before the fix.
        [Theory]
        [MemberData(nameof(Controllers.WithTemplate), MemberType = typeof(Controllers))]
        public async Task DropDown_QueryTemplate_WithoutSearch_ReturnsFirstPage(string controller)
        {
            var page = await client.GetAsync($"/dyndata/{controller}/vCategory/dropdown?keyField=CategoryId&labelField=CategoryName").OkJsonAsync();

            Assert.Equal(PagingKeys, page.Keys());
            Assert.Equal(20, page.Value<int>("pageSize"));
            Assert.Equal(5, page.Value<int>("totalRows"));
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, page["items"].Ids("CategoryId"));
        }
    }
}
