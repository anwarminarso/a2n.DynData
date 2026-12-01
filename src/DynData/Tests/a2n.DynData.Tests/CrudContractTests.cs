using System.Net;
using Newtonsoft.Json.Linq;
using Xunit;

namespace a2n.DynData.Tests
{
    /// <summary>
    /// read, create, update and delete. This class has its own host and database because it
    /// changes data. Each test works on rows of its own: Supplier rows it creates, or the product
    /// range reserved for it, shifted per controller.
    /// </summary>
    public class CrudContractTests : IClassFixture<ApiFixture>
    {
        private readonly ApiFixture fixture;
        private readonly HttpClient client;

        public CrudContractTests(ApiFixture fixture)
        {
            this.fixture = fixture;
            client = fixture.Client;
        }

        // t3 denies the Supplier view, so the write tests use Product rows.
        private static int Offset(string controller)
        {
            return controller == ApiFixture.Table ? 0 : controller == ApiFixture.Template ? 1 : 2;
        }

        private Product FindProduct(int id)
        {
            return fixture.WithDb(db => db.Products.SingleOrDefault(p => p.ProductId == id));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Read_ByPrimaryKey_ReturnsTheRow(string controller)
        {
            var row = await client.PostJsonAsync($"/dyndata/{controller}/Category/read", new { CategoryId = 4 }).OkJsonAsync();

            Assert.Equal(new[] { "CategoryId", "CategoryName", "Description" }, row.Keys());
            Assert.Equal(4, row.Value<int>("CategoryId"));
            Assert.Equal("Grains", row.Value<string>("CategoryName"));
            Assert.Equal("Grains description", row.Value<string>("Description"));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Read_KeyThatDoesNotExist_Returns204WithoutBody(string controller)
        {
            var response = await client.PostJsonAsync($"/dyndata/{controller}/Category/read", new { CategoryId = 4000 });

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        }

        [Theory]
        [InlineData(ApiFixture.Table, "{}")]
        [InlineData(ApiFixture.Table, "[{\"CategoryId\":4}]")]
        [InlineData(ApiFixture.Template, "{}")]
        [InlineData(ApiFixture.Template, "[{\"CategoryId\":4}]")]
        [InlineData(ApiFixture.Auth, "{}")]
        [InlineData(ApiFixture.Auth, "[{\"CategoryId\":4}]")]
        public async Task Read_EmptyObjectOrArray_Returns404(string controller, string body)
        {
            var response = await client.PostJsonAsync($"/dyndata/{controller}/Category/read", body);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Theory]
        [MemberData(nameof(Controllers.WithTemplate), MemberType = typeof(Controllers))]
        public async Task Read_QueryTemplate_ReturnsTheProjectedRow(string controller)
        {
            var row = await client.PostJsonAsync($"/dyndata/{controller}/vCategory/read", new { CategoryId = 3 }).OkJsonAsync();

            Assert.Equal(new[] { "CategoryId", "CategoryName" }, row.Keys());
            Assert.Equal("Dairy", row.Value<string>("CategoryName"));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Create_Object_ReturnsArrayWithTheGeneratedKey(string controller)
        {
            var name = $"Created by {controller}";

            var created = await client.PostJsonAsync($"/dyndata/{controller}/Product/create", new { ProductName = name, CategoryId = 2, UnitPrice = 9.25 }).OkJsonAsync();

            Assert.Equal(JTokenType.Array, created.Type);
            var row = Assert.Single(created);
            Assert.Equal(new[] { "ProductId", "ProductName", "CategoryId", "UnitPrice", "Discontinued", "CreatedOn", "Category" }, row.Keys());
            var id = row.Value<int>("ProductId");
            Assert.True(id > TestDbContext.ProductCount);
            Assert.Equal(name, row.Value<string>("ProductName"));
            Assert.Equal(9.25, row.Value<double>("UnitPrice"));
            Assert.False(row.Value<bool>("Discontinued"));
            Assert.Equal(JTokenType.Null, row["CreatedOn"].Type);

            var stored = FindProduct(id);
            Assert.Equal(name, stored.ProductName);
            Assert.Equal(2, stored.CategoryId);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Create_Array_InsertsEveryRow(string controller)
        {
            var created = await client.PostJsonAsync($"/dyndata/{controller}/Product/create", new[]
            {
                new { ProductName = $"Batch A {controller}" },
                new { ProductName = $"Batch B {controller}" },
            }).OkJsonAsync();

            Assert.Equal(2, created.Count());
            Assert.Equal($"Batch A {controller}", created[0].Value<string>("ProductName"));
            Assert.Equal($"Batch B {controller}", created[1].Value<string>("ProductName"));
            Assert.NotEqual(created[0].Value<int>("ProductId"), created[1].Value<int>("ProductId"));
            Assert.Equal(2, fixture.WithDb(db => db.Products.Count(p => p.ProductName.EndsWith($"Batch A {controller}") || p.ProductName.EndsWith($"Batch B {controller}"))));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Update_Object_ChangesOnlyTheFieldsThatWereSent(string controller)
        {
            var id = 10 + Offset(controller);
            var before = FindProduct(id);

            var updated = await client.PostJsonAsync($"/dyndata/{controller}/Product/update", new { ProductId = id, ProductName = "Renamed", Discontinued = true }).OkJsonAsync();

            var row = Assert.Single(updated);
            Assert.Equal(id, row.Value<int>("ProductId"));
            Assert.Equal("Renamed", row.Value<string>("ProductName"));
            Assert.True(row.Value<bool>("Discontinued"));

            var after = FindProduct(id);
            Assert.Equal("Renamed", after.ProductName);
            Assert.True(after.Discontinued);
            Assert.Equal(before.CategoryId, after.CategoryId);
            Assert.Equal(before.UnitPrice, after.UnitPrice);
            Assert.Equal(before.CreatedOn, after.CreatedOn);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Update_NullValue_ClearsTheField(string controller)
        {
            var id = 20 + Offset(controller);
            Assert.NotNull(FindProduct(id).UnitPrice);

            await client.PostJsonAsync($"/dyndata/{controller}/Product/update", $"{{\"ProductId\":{id},\"UnitPrice\":null}}").OkJsonAsync();

            Assert.Null(FindProduct(id).UnitPrice);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Update_Array_ChangesEveryRow(string controller)
        {
            var first = 30 + Offset(controller);
            var second = 34 + Offset(controller);

            var updated = await client.PostJsonAsync($"/dyndata/{controller}/Product/update", new[]
            {
                new { ProductId = first, UnitPrice = 1000.5 },
                new { ProductId = second, UnitPrice = 2000.5 },
            }).OkJsonAsync();

            Assert.Equal(new[] { first, second }, updated.Ids("ProductId"));
            Assert.Equal(1000.5, FindProduct(first).UnitPrice);
            Assert.Equal(2000.5, FindProduct(second).UnitPrice);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Delete_Object_ReturnsTheDeletedRow(string controller)
        {
            var id = 40 + Offset(controller);

            var deleted = await client.PostJsonAsync($"/dyndata/{controller}/Product/delete", new { ProductId = id }).OkJsonAsync();

            var row = Assert.Single(deleted);
            Assert.Equal(id, row.Value<int>("ProductId"));
            Assert.Equal($"Product {id:00}", row.Value<string>("ProductName"));
            Assert.Null(FindProduct(id));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Delete_Array_DeletesEveryRow(string controller)
        {
            var first = 50 + Offset(controller);
            var second = 54 + Offset(controller);

            var deleted = await client.PostJsonAsync($"/dyndata/{controller}/Product/delete", new[] { new { ProductId = first }, new { ProductId = second } }).OkJsonAsync();

            Assert.Equal(new[] { first, second }, deleted.Ids("ProductId"));
            Assert.Null(FindProduct(first));
            Assert.Null(FindProduct(second));
        }

        // A query template with a CRUD table is read through the view and written through the
        // table that metadata reports as crudTableName.
        [Theory]
        [MemberData(nameof(Controllers.WithTemplate), MemberType = typeof(Controllers))]
        public async Task QueryTemplate_IsWrittenThroughItsCrudTable(string controller)
        {
            var metadata = await client.GetAsync($"/dyndata/{controller}/vCategory/metadata").OkJsonAsync();
            var table = metadata.Value<string>("crudTableName");
            var id = 1 + Offset(controller);

            await client.PostJsonAsync($"/dyndata/{controller}/{table}/update", new { CategoryId = id, CategoryName = $"Renamed {controller}" }).OkJsonAsync();

            var row = await client.PostJsonAsync($"/dyndata/{controller}/vCategory/read", new { CategoryId = id }).OkJsonAsync();
            Assert.Equal($"Renamed {controller}", row.Value<string>("CategoryName"));
        }
    }
}
