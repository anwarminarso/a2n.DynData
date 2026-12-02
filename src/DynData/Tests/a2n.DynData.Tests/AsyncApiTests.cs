using System.Text;
using Newtonsoft.Json.Linq;
using Xunit;

namespace a2n.DynData.Tests
{
    /// <summary>A handler that produces its export asynchronously.</summary>
    public class AsyncEventHandler : DynDbContextEventHandler
    {
        public override async Task<DynDataExportResult> OnExportAsync(string format, string viewName, Type valueType, Metadata[] metadataArr, IQueryable<dynamic> qry, CancellationToken cancellationToken)
        {
            if (format != "txt")
                return await base.OnExportAsync(format, viewName, valueType, metadataArr, qry, cancellationToken);
            await Task.Yield();
            return new DynDataExportResult(Encoding.UTF8.GetBytes($"async {viewName}"), "text/plain", $"{viewName}.txt");
        }
    }

    /// <summary>A handler that leaves the export alone.</summary>
    public class NoExportEventHandler : DynDbContextEventHandler
    {
    }

    public class AsyncEventHandlerFixture : ApiFixture
    {
        protected override DynDbContextEventHandler CreateHandler()
        {
            return new AsyncEventHandler();
        }
    }

    /// <summary>
    /// The asynchronous members added next to the synchronous ones: they have to do the same
    /// thing. This class changes data, so it has its own host.
    /// </summary>
    public class AsyncApiTests : IClassFixture<AsyncEventHandlerFixture>
    {
        private readonly ApiFixture fixture;

        public AsyncApiTests(AsyncEventHandlerFixture fixture)
        {
            this.fixture = fixture;
        }

        private static JObject Key(int productId)
        {
            return new JObject { ["ProductId"] = productId };
        }

        private static (byte[] Buffer, string MimeType, string FileName) ExportSync(TestDbContext db, string format)
        {
            DefaultExport.OnExport(format, "Product", typeof(Product), db.GetMetadata("Product"), db.GetQueryable("Product"), out var buffer, out var mimeType, out var fileName);
            return (buffer, mimeType, fileName);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Export_UsesOnExportAsyncOfTheHandler(string controller)
        {
            var custom = await fixture.Client.PostJsonAsync($"/dyndata/{controller}/Category/export", new { format = "txt" });
            var builtIn = await fixture.Client.PostJsonAsync($"/dyndata/{controller}/Category/export", new { format = "csv" });

            Assert.Equal("text/plain", custom.MediaType());
            Assert.Equal("async Category", await custom.Content.ReadAsStringAsync());
            Assert.Equal("text/csv", builtIn.MediaType());
            Assert.Equal("Category.csv", builtIn.Content.Headers.ContentDisposition.FileNameStar);
        }

        [Fact]
        public async Task OnExportAsync_HandlerThatOverridesOnExport_StillRunsItsOverride()
        {
            using var scope = fixture.CreateScope(out var db);

            var result = await new LegacyEventHandler().OnExportAsync("txt", "Product", typeof(Product), db.GetMetadata("Product"), db.GetQueryable("Product"), CancellationToken.None);

            Assert.Equal("Product: 57 rows", Encoding.UTF8.GetString(result.Buffer));
            Assert.Equal("text/plain", result.MimeType);
            Assert.Equal("Product.txt", result.FileName);
        }

        [Fact]
        public async Task OnExportAsync_HandlerWithoutOverride_RunsTheDefaultExport()
        {
            using var scope = fixture.CreateScope(out var db);
            var expected = ExportSync(db, "csv");

            var result = await new NoExportEventHandler().OnExportAsync("csv", "Product", typeof(Product), db.GetMetadata("Product"), db.GetQueryable("Product"), CancellationToken.None);

            Assert.Equal(expected.Buffer, result.Buffer);
            Assert.Equal(expected.MimeType, result.MimeType);
            Assert.Equal(expected.FileName, result.FileName);
        }

        [Theory]
        [InlineData("csv")]
        [InlineData("xlsx")]
        [InlineData("pdf")]
        public async Task DefaultExport_OnExportAsync_MatchesOnExport(string format)
        {
            using var scope = fixture.CreateScope(out var db);
            var expected = ExportSync(db, format);

            var result = await DefaultExport.OnExportAsync(format, "Product", typeof(Product), db.GetMetadata("Product"), db.GetQueryable("Product"));

            Assert.Equal(expected.MimeType, result.MimeType);
            Assert.Equal(expected.FileName, result.FileName);
            if (format == "xlsx")
                // a zip archive stores the time it was written, so compare the size only
                Assert.Equal(expected.Buffer.Length, result.Buffer.Length);
            else
                Assert.Equal(expected.Buffer, result.Buffer);
        }

        [Theory]
        [InlineData("csv")]
        [InlineData("xlsx")]
        public async Task DefaultExport_OnExportAsync_StopsWhenCancelled(string format)
        {
            using var scope = fixture.CreateScope(out var db);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                DefaultExport.OnExportAsync(format, "Product", typeof(Product), db.GetMetadata("Product"), db.GetQueryable("Product"), cancelled.Token));
        }

        [Fact]
        public async Task DefaultExport_OnExportAsync_AcceptsAQueryThatIsNotAsync()
        {
            using var scope = fixture.CreateScope(out var db);
            var rows = new[] { new Category { CategoryId = 1, CategoryName = "In memory" } };

            var result = await DefaultExport.OnExportAsync("csv", "Category", typeof(Category), db.GetMetadata("Category"), rows.AsQueryable());

            Assert.Contains("\"1\",\"In memory\",\"\"", Encoding.UTF8.GetString(result.Buffer));
        }

        [Fact]
        public async Task FindByKeyAsync_MatchesFindByKey()
        {
            using var scope = fixture.CreateScope(out var db);

            Assert.Same(db.FindByKey("Product", Key(3)), await db.FindByKeyAsync("Product", Key(3)));
            Assert.Same(db.FindByKey(typeof(Product), Key(4)), await db.FindByKeyAsync(typeof(Product), Key(4)));
            Assert.Null(await db.FindByKeyAsync("Product", Key(9999)));
            Assert.Null(await db.FindByKeyAsync("Product", new JObject()));
            await Assert.ThrowsAsync<Exception>(() => db.FindByKeyAsync("NoSuchTable", Key(1)));
        }

        [Fact]
        public async Task UpdateAsync_MatchesUpdate()
        {
            using var scope = fixture.CreateScope(out var db);

            var viaSync = db.Update("Product", JToken.Parse("{'ProductId': 12, 'ProductName': 'sync', 'UnitPrice': null}"));
            var viaAsync = await db.UpdateAsync("Product", JToken.Parse("[{'ProductId': 13, 'ProductName': 'async', 'UnitPrice': null}, {'ProductId': 14, 'Discontinued': true}]"));
            await db.SaveChangesAsync();

            Assert.Equal(new[] { 12 }, viaSync.Cast<Product>().Select(p => p.ProductId));
            Assert.Equal(new[] { 13, 14 }, viaAsync.Cast<Product>().Select(p => p.ProductId));
            var stored = fixture.WithDb(d => d.Products.Where(p => p.ProductId >= 12 && p.ProductId <= 14).OrderBy(p => p.ProductId).ToArray());
            Assert.Equal(new[] { "sync", "async", "Product 14" }, stored.Select(p => p.ProductName));
            Assert.Equal(new double?[] { null, null, 21 }, stored.Select(p => p.UnitPrice));
            Assert.Equal(new[] { false, false, true }, stored.Select(p => p.Discontinued));

            var syncError = Assert.Throws<Exception>(() => db.Update("Product", JToken.Parse("{'ProductId': 9999}")));
            var asyncError = await Assert.ThrowsAsync<Exception>(() => db.UpdateAsync("Product", JToken.Parse("{'ProductId': 9999}")));
            Assert.Equal(syncError.Message, asyncError.Message);
        }

        [Fact]
        public async Task DeleteAsync_MatchesDelete()
        {
            using var scope = fixture.CreateScope(out var db);

            var viaSync = db.Delete("Product", JToken.Parse("{'ProductId': 22}"));
            var viaAsync = await db.DeleteAsync("Product", JToken.Parse("[{'ProductId': 23}, {'ProductId': 24}]"));
            await db.SaveChangesAsync();

            Assert.Equal(new[] { 22 }, viaSync.Cast<Product>().Select(p => p.ProductId));
            Assert.Equal(new[] { 23, 24 }, viaAsync.Cast<Product>().Select(p => p.ProductId));
            Assert.Equal(0, fixture.WithDb(d => d.Products.Count(p => p.ProductId >= 22 && p.ProductId <= 24)));

            var syncError = Assert.Throws<Exception>(() => db.Delete("Product", JToken.Parse("{'ProductId': 9999}")));
            var asyncError = await Assert.ThrowsAsync<Exception>(() => db.DeleteAsync("Product", JToken.Parse("{'ProductId': 9999}")));
            Assert.Equal(syncError.Message, asyncError.Message);
        }

        [Fact]
        public async Task QueryTemplate_FindByKeyAsync_MatchesFindByKey()
        {
            using var scope = fixture.CreateScope(out var db);
            var template = new TestTemplate();

            object viaSync = template.FindByKey(db, scope.ServiceProvider, "vCategory", new JObject { ["CategoryId"] = 2 });
            object viaAsync = await template.FindByKeyAsync(db, scope.ServiceProvider, "vCategory", new JObject { ["CategoryId"] = 2 });

            Assert.Equal("{\"CategoryId\":2,\"CategoryName\":\"Condiments\"}", JToken.FromObject(viaAsync).ToString(Newtonsoft.Json.Formatting.None));
            Assert.Equal(JToken.FromObject(viaSync).ToString(), JToken.FromObject(viaAsync).ToString());
            Assert.Null(await template.FindByKeyAsync(db, scope.ServiceProvider, "vCategory", new JObject { ["CategoryId"] = 9999 }));
            // no primary key value in the request, or a view without a primary key
            Assert.Null(await template.FindByKeyAsync(db, scope.ServiceProvider, "vCategory", new JObject { ["CategoryName"] = "Dairy" }));
            Assert.Null(await template.FindByKeyAsync(db, scope.ServiceProvider, "vProduct", new JObject { ["ProductId"] = 1 }));
        }
    }
}
