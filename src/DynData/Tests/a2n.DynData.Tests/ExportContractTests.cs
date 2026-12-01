using System.Net;
using Xunit;

namespace a2n.DynData.Tests
{
    /// <summary>export and datatable/export: file name, content type and the CSV text itself.</summary>
    [Collection(ReadOnlyApiCollection.Name)]
    public class ExportContractTests
    {
        private const string XlsxMediaType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        private readonly HttpClient client;

        public ExportContractTests(ApiFixture fixture)
        {
            client = fixture.Client;
        }

        private static async Task<string[]> CsvLinesAsync(HttpResponseMessage response, string fileName)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/csv", response.MediaType());
            Assert.Equal("attachment", response.Content.Headers.ContentDisposition.DispositionType);
            Assert.Equal(fileName, response.Content.Headers.ContentDisposition.FileNameStar);
            var text = await response.Content.ReadAsStringAsync();
            return text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        }

        private static async Task AssertXlsxAsync(HttpResponseMessage response, string fileName)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(XlsxMediaType, response.MediaType());
            Assert.Equal(fileName, response.Content.Headers.ContentDisposition.FileNameStar);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            // an xlsx file is a zip archive
            Assert.True(bytes.Length > 4);
            Assert.Equal(new byte[] { (byte)'P', (byte)'K' }, bytes.Take(2));
        }

        private static readonly string[] CategoryCsv =
        {
            "\"Category Id\",\"Category Name\",\"Description\"",
            "\"1\",\"Beverages\",\"Beverages description\"",
            "\"2\",\"Condiments\",\"Condiments description\"",
            "\"3\",\"Dairy\",\"Dairy description\"",
            "\"4\",\"Grains\",\"Grains description\"",
            "\"5\",\"Seafood\",\"Seafood description\"",
        };

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Export_WithoutFormat_WritesCsvWithLabelsAsHeader(string controller)
        {
            var response = await client.PostJsonAsync($"/dyndata/{controller}/Category/export", "{}");

            Assert.Equal(CategoryCsv, await CsvLinesAsync(response, "Category.csv"));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Export_Csv_WritesEveryRow_WithRulesAndOrderApplied(string controller)
        {
            var all = await client.PostJsonAsync($"/dyndata/{controller}/Product/export", new { format = "csv" });
            var allLines = await CsvLinesAsync(all, "Product.csv");
            Assert.Equal("\"Product Id\",\"Product Name\",\"Category Id\",\"Unit Price\",\"Discontinued\",\"Created On\"", allLines[0]);
            Assert.Equal(1 + 57, allLines.Length);

            var filtered = await client.PostJsonAsync($"/dyndata/{controller}/Product/export", new
            {
                format = "CSV",
                orderBy = "ProductId",
                ascending = false,
                rules = new[] { new { ReferenceFieldName = "ProductId", Operator = "LessThanOrEqual", CompareFieldValue = "3" } }
            });
            var filteredLines = await CsvLinesAsync(filtered, "Product.csv");
            Assert.Equal(1 + 3, filteredLines.Length);
            Assert.StartsWith("\"3\",\"Product 03\",\"3\",", filteredLines[1]);
            Assert.StartsWith("\"1\",\"Product 01\",\"1\",", filteredLines[3]);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Export_Xlsx_ReturnsAWorkbook(string controller)
        {
            var response = await client.PostJsonAsync($"/dyndata/{controller}/Category/export", new { format = "xlsx" });

            await AssertXlsxAsync(response, "Category.xlsx");
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task Export_UnknownFormat_Returns404(string controller)
        {
            var response = await client.PostJsonAsync($"/dyndata/{controller}/Category/export", new { format = "pdf" });

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Theory]
        [MemberData(nameof(Controllers.WithTemplate), MemberType = typeof(Controllers))]
        public async Task Export_QueryTemplate_NamesTheFileAfterTheView(string controller)
        {
            var response = await client.PostJsonAsync($"/dyndata/{controller}/vCategory/export", "{}");

            var lines = await CsvLinesAsync(response, "V Category.csv");
            Assert.Equal("\"Category Id\",\"Category Name\"", lines[0]);
            Assert.Equal("\"5\",\"Seafood\"", lines[5]);
            Assert.Equal(1 + 5, lines.Length);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task DataTableExport_WithoutFormat_WritesCsvOfEveryRow(string controller)
        {
            var response = await client.PostFormAsync($"/dyndata/{controller}/Category/datatable/export");

            Assert.Equal(CategoryCsv, await CsvLinesAsync(response, "Category.csv"));
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task DataTableExport_AppliesGlobalSearchFilterAndOrder(string controller)
        {
            // the export request has its own field names: globalSearch, orderBy and dir
            var response = await client.PostFormAsync($"/dyndata/{controller}/Product/datatable/export",
                ("format", "csv"),
                ("globalSearch", "Product 1"),
                ("externalFilter", "{\"CategoryId\":\"1\"}"),
                ("orderBy", "ProductId"), ("dir", "desc"));

            var lines = await CsvLinesAsync(response, "Product.csv");
            Assert.Equal(1 + 2, lines.Length);
            Assert.StartsWith("\"16\",\"Product 16\",", lines[1]);
            Assert.StartsWith("\"11\",\"Product 11\",", lines[2]);
        }

        [Theory]
        [MemberData(nameof(Controllers.All), MemberType = typeof(Controllers))]
        public async Task DataTableExport_Xlsx_ReturnsAWorkbook(string controller)
        {
            var response = await client.PostFormAsync($"/dyndata/{controller}/Product/datatable/export", ("format", "xlsx"));

            await AssertXlsxAsync(response, "Product.xlsx");
        }
    }
}
