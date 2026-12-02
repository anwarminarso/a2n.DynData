using System.Net;
using System.Text;
using Newtonsoft.Json.Linq;
using Xunit;

namespace a2n.DynData.Tests
{
    /// <summary>
    /// A handler the way applications have written them so far: it overrides the synchronous
    /// hooks, including OnExport with its out parameters.
    /// It must not override OnMetaGenerated: metadata is cached per context type for the whole
    /// process, so that would leak into every other test host.
    /// </summary>
    public class LegacyEventHandler : DynDbContextEventHandler
    {
        public const string Veto = "veto";

        public override bool OnBeforeCreate(DynDbContext db, Type valueType, object value)
        {
            // value is the entity, or an array of entities when the request body was an array
            var rows = value as object[] ?? new[] { value };
            return !rows.OfType<Product>().Any(p => p.ProductName == Veto);
        }
        public override bool OnBeforeUpdate(DynDbContext db, Type valueType, object originalValue, JObject valueToModified)
        {
            return valueToModified.Value<string>(nameof(Product.ProductName)) != Veto;
        }
        public override void OnAfterUpdate(DynDbContext db, Type valueType, object modifiedValue)
        {
            if (modifiedValue is Product product)
                product.CreatedOn = new DateTime(2030, 1, 1);
        }
        public override bool OnBeforeDelete(DynDbContext db, Type valueType, object value)
        {
            return !(value is Product product && product.Discontinued);
        }
        public override void OnExport(string format, string viewName, Type valueType, Metadata[] metadataArr, IQueryable<dynamic> qry, out byte[] buffer, out string mimeType, out string fileName)
        {
            if (format == "txt")
            {
                // a format of its own
                buffer = Encoding.UTF8.GetBytes($"{viewName}: {qry.Count()} rows");
                mimeType = "text/plain";
                fileName = $"{viewName}.txt";
                return;
            }
            // the built-in formats under another file name
            base.OnExport(format, viewName, valueType, metadataArr, qry, out buffer, out mimeType, out fileName);
            fileName = "custom-" + fileName;
        }
    }

    public class LegacyEventHandlerFixture : ApiFixture
    {
        protected override DynDbContextEventHandler CreateHandler()
        {
            return new LegacyEventHandler();
        }
    }

    /// <summary>
    /// The hooks of DynDbContextEventHandler as seen through the API. The handler only uses what
    /// existed before the endpoints became asynchronous, so these tests show that such handlers
    /// keep working unchanged.
    /// </summary>
    public class EventHandlerContractTests : IClassFixture<LegacyEventHandlerFixture>
    {
        private readonly ApiFixture fixture;
        private readonly HttpClient client;

        public EventHandlerContractTests(LegacyEventHandlerFixture fixture)
        {
            this.fixture = fixture;
            client = fixture.Client;
        }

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
        public async Task Create_RefusedByOnBeforeCreate_Returns204AndInsertsNothing(string controller)
        {
            var single = await client.PostJsonAsync($"/dyndata/{controller}/Product/create", new { ProductName = LegacyEventHandler.Veto });
            var batch = await client.PostJsonAsync($"/dyndata/{controller}/Product/create", new[] { new { ProductName = $"ok {controller}" }, new { ProductName = LegacyEventHandler.Veto } });

            Assert.Equal(HttpStatusCode.NoContent, single.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, batch.StatusCode);
            Assert.Equal(0, fixture.WithDb(db => db.Products.Count(p => p.ProductName == LegacyEventHandler.Veto || p.ProductName == $"ok {controller}")));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Create_AllowedByOnBeforeCreate_InsertsTheRow(string controller)
        {
            var created = await client.PostJsonAsync($"/dyndata/{controller}/Product/create", new { ProductName = $"allowed {controller}" }).OkJsonAsync();

            Assert.Equal($"allowed {controller}", Assert.Single(created).Value<string>("ProductName"));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Update_RefusedByOnBeforeUpdate_SkipsThatRowOnly(string controller)
        {
            var refused = 11 + Offset(controller);
            var accepted = 21 + Offset(controller);

            var updated = await client.PostJsonAsync($"/dyndata/{controller}/Product/update", new[]
            {
                new { ProductId = refused, ProductName = LegacyEventHandler.Veto },
                new { ProductId = accepted, ProductName = $"accepted {controller}" },
            }).OkJsonAsync();

            Assert.Equal(new[] { accepted }, updated.Ids("ProductId"));
            Assert.Equal($"Product {refused:00}", FindProduct(refused).ProductName);
            Assert.Equal($"accepted {controller}", FindProduct(accepted).ProductName);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Update_OnAfterUpdate_CanChangeTheRowBeforeItIsSaved(string controller)
        {
            var id = 31 + Offset(controller);

            var updated = await client.PostJsonAsync($"/dyndata/{controller}/Product/update", new { ProductId = id, UnitPrice = 5.5 }).OkJsonAsync();

            Assert.Equal("2030-01-01T00:00:00", Assert.Single(updated).Value<string>("CreatedOn"));
            Assert.Equal(new DateTime(2030, 1, 1), FindProduct(id).CreatedOn);
            Assert.Equal(5.5, FindProduct(id).UnitPrice);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Delete_RefusedByOnBeforeDelete_SkipsThatRowOnly(string controller)
        {
            // products 40 and 50 are discontinued, which this handler refuses to delete
            var refused = controller == ApiFixture.Table ? 40 : controller == ApiFixture.Template ? 50 : 30;
            var accepted = 41 + Offset(controller);

            var deleted = await client.PostJsonAsync($"/dyndata/{controller}/Product/delete", new[] { new { ProductId = refused }, new { ProductId = accepted } }).OkJsonAsync();

            Assert.Equal(new[] { accepted }, deleted.Ids("ProductId"));
            Assert.NotNull(FindProduct(refused));
            Assert.Null(FindProduct(accepted));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Export_OnExportOverride_ChoosesTheFile(string controller)
        {
            var csv = await client.PostJsonAsync($"/dyndata/{controller}/Category/export", new { format = "csv" });
            var viaDataTable = await client.PostFormAsync($"/dyndata/{controller}/Category/datatable/export", ("format", "csv"));

            foreach (var response in new[] { csv, viaDataTable })
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("text/csv", response.MediaType());
                Assert.Equal("custom-Category.csv", response.Content.Headers.ContentDisposition.FileNameStar);
                Assert.StartsWith("\"Category Id\",\"Category Name\",\"Description\"", await response.Content.ReadAsStringAsync());
            }
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Export_OnExportOverride_CanAddAFormat(string controller)
        {
            var export = await client.PostJsonAsync($"/dyndata/{controller}/Category/export", new { format = "TXT" });
            var viaDataTable = await client.PostFormAsync($"/dyndata/{controller}/Category/datatable/export", ("format", "txt"), ("globalSearch", "ea"));

            Assert.Equal("text/plain", export.MediaType());
            Assert.Equal("Category.txt", export.Content.Headers.ContentDisposition.FileNameStar);
            Assert.Equal("Category: 5 rows", await export.Content.ReadAsStringAsync());
            Assert.Equal("Category: 1 rows", await viaDataTable.Content.ReadAsStringAsync());
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Export_FormatUnknownToTheHandler_Returns404(string controller)
        {
            var response = await client.PostJsonAsync($"/dyndata/{controller}/Category/export", new { format = "pdf" });

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }
}
