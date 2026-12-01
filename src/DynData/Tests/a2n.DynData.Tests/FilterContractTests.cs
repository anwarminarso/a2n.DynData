using Newtonsoft.Json.Linq;
using Xunit;

namespace a2n.DynData.Tests
{
    /// <summary>
    /// The "rules" filter of list: operators, value formats and how rules are combined.
    /// Seed reminder: product n has category ((n - 1) % 5) + 1, price n * 1.5 (none for 7, 27, 47),
    /// is discontinued when n is a multiple of 10, and was created on 2024-01-01 plus n days.
    /// </summary>
    [Collection(ReadOnlyApiCollection.Name)]
    public class FilterContractTests
    {
        private readonly HttpClient client;

        public FilterContractTests(ApiFixture fixture)
        {
            client = fixture.Client;
        }

        private static object Rule(string field, string op, string value, string logicalOperator = "And")
        {
            return new { ReferenceFieldName = field, Operator = op, CompareFieldValue = value, LogicalOperator = logicalOperator, IsBracket = false };
        }

        private async Task<int[]> FilterAsync(string controller, string view, params object[] rules)
        {
            var page = await client.PostJsonAsync($"/dyndata/{controller}/{view}/list", new { pageSize = 1000, rules }).OkJsonAsync();
            var ids = page["items"].Ids("ProductId");
            Assert.Equal(ids.Length, page.Value<int>("totalRows"));
            return ids;
        }

        private static int[] Products(Func<int, bool> predicate)
        {
            return Enumerable.Range(1, TestDbContext.ProductCount).Where(predicate).ToArray();
        }

        [Theory]
        [InlineData("ProductId", "Equal", "12", new[] { 12 })]
        [InlineData("ProductId", "NotEqual", "12", null)]
        [InlineData("ProductId", "GreaterThan", "55", new[] { 56, 57 })]
        [InlineData("ProductId", "GreaterThanOrEqual", "55", new[] { 55, 56, 57 })]
        [InlineData("ProductId", "LessThan", "3", new[] { 1, 2 })]
        [InlineData("ProductId", "LessThanOrEqual", "3", new[] { 1, 2, 3 })]
        [InlineData("ProductId", "In", "[3, 30, 300]", new[] { 3, 30 })]
        [InlineData("ProductName", "Equal", "Product 09", new[] { 9 })]
        [InlineData("ProductName", "Equal", "\"Product 09\"", new[] { 9 })]
        [InlineData("ProductName", "Contains", "uct 5", new[] { 50, 51, 52, 53, 54, 55, 56, 57 })]
        [InlineData("ProductName", "StartsWith", "Product 0", new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 })]
        [InlineData("ProductName", "EndsWith", "7", new[] { 7, 17, 27, 37, 47, 57 })]
        [InlineData("ProductName", "In", "[\"Product 01\", \"Product 57\"]", new[] { 1, 57 })]
        [InlineData("UnitPrice", "GreaterThan", "81", new[] { 55, 56, 57 })]
        [InlineData("UnitPrice", "Equal", "4.5", new[] { 3 })]
        [InlineData("UnitPrice", "IsNullOrEmpty", null, new[] { 7, 27, 47 })]
        [InlineData("Discontinued", "Equal", "true", new[] { 10, 20, 30, 40, 50 })]
        [InlineData("CreatedOn", "GreaterThanOrEqual", "2024-02-25", new[] { 55, 56, 57 })]
        [InlineData("CreatedOn", "LessThan", "\"2024-01-04T00:00:00\"", new[] { 1, 2 })]
        public async Task List_Rule_Operator(string field, string op, string value, int[] expected)
        {
            expected ??= Products(n => n != 12);
            foreach (var controller in new[] { ApiFixture.Table, ApiFixture.Template, ApiFixture.Auth })
                Assert.Equal(expected, await FilterAsync(controller, "Product", Rule(field, op, value)));
        }

        [Theory]
        [InlineData("ProductId", "NotIn", "[1, 2, 3]")]
        [InlineData("UnitPrice", "IsNotNullOrEmpty", null)]
        public async Task List_Rule_NegativeOperator(string field, string op, string value)
        {
            int[] expected = op == "NotIn" ? Products(n => n > 3) : Products(n => n % 20 != 7);
            Assert.Equal(expected, await FilterAsync(ApiFixture.Table, "Product", Rule(field, op, value)));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task List_SeveralRules_AreCombinedWithTheLogicalOperatorOfEachRule(string controller)
        {
            var and = await FilterAsync(controller, "Product",
                Rule("CategoryId", "Equal", "5"),
                Rule("Discontinued", "Equal", "true"));
            Assert.Equal(new[] { 10, 20, 30, 40, 50 }, and);

            var or = await FilterAsync(controller, "Product",
                Rule("ProductId", "LessThan", "3"),
                Rule("ProductId", "GreaterThan", "55", logicalOperator: "Or"));
            Assert.Equal(new[] { 1, 2, 56, 57 }, or);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task List_BracketRule_GroupsItsChildren(string controller)
        {
            // CategoryId = 1 AND (ProductId < 10 OR ProductId > 50)
            var bracket = new
            {
                IsBracket = true,
                LogicalOperator = "And",
                Children = new[]
                {
                    Rule("ProductId", "LessThan", "10"),
                    Rule("ProductId", "GreaterThan", "50", logicalOperator: "Or"),
                }
            };

            var ids = await FilterAsync(controller, "Product", Rule("CategoryId", "Equal", "1"), bracket);

            Assert.Equal(new[] { 1, 6, 51, 56 }, ids);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task List_RulesOrderByAndPaging_WorkTogether(string controller)
        {
            var page = await client.PostJsonAsync($"/dyndata/{controller}/Product/list", new
            {
                pageIndex = 1,
                pageSize = 5,
                orderBy = "ProductId",
                ascending = false,
                rules = new[] { Rule("CategoryId", "Equal", "2") }
            }).OkJsonAsync();

            Assert.Equal(12, page.Value<int>("totalRows"));
            Assert.Equal(3, page.Value<int>("totalPages"));
            Assert.Equal(1, page.Value<int>("pageIndex"));
            Assert.Equal(new[] { 32, 27, 22, 17, 12 }, page["items"].Ids("ProductId"));
        }

        [Theory]
        [MemberData(nameof(Controllers.WithTemplate), MemberType = typeof(Controllers))]
        public async Task List_QueryTemplate_RulesUseTheProjectedFields(string controller)
        {
            var ids = await FilterAsync(controller, "vProduct",
                Rule("CategoryName", "Equal", "Seafood"),
                Rule("ProductId", "LessThanOrEqual", "20"));

            Assert.Equal(new[] { 5, 10, 15, 20 }, ids);
        }
    }
}
