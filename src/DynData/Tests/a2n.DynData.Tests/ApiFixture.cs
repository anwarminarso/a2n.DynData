using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace a2n.DynData.Tests
{
    /// <summary>
    /// An in-memory host with the three controller variants registered next to each other, on its
    /// own SQLite database file:
    ///   /dyndata/t1  DynDataController&lt;TDbContext&gt;
    ///   /dyndata/t2  DynDataController&lt;TDbContext, TTemplate&gt;
    ///   /dyndata/t3  DynDataController&lt;TDbContext, TTemplate, TApiAuth&gt;
    /// Requests are authenticated when they carry an X-User header.
    /// </summary>
    public class ApiFixture : IAsyncLifetime
    {
        public const string Table = "t1";
        public const string Template = "t2";
        public const string Auth = "t3";

        private WebApplication app;
        private string dbPath;

        /// <summary>Authenticated client.</summary>
        public HttpClient Client { get; private set; }
        /// <summary>Client that sends no credentials.</summary>
        public HttpClient AnonymousClient { get; private set; }

        protected virtual void ConfigureServices(IServiceCollection services)
        {
        }

        /// <summary>The event handler of the DbContext, or null for none.</summary>
        protected virtual DynDbContextEventHandler CreateHandler()
        {
            return null;
        }

        public async Task InitializeAsync()
        {
            dbPath = Path.Combine(Path.GetTempPath(), $"dyndata-tests-{Guid.NewGuid():N}.db");
            var setting = new DatabaseServer { Provider = DatabaseProvider.Sqlite, ConnectionString = $"Data Source={dbPath}" };

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, null);
            builder.Services.AddAuthorization();
            builder.Services.AddControllers().AddNewtonsoftJson(x => x.UseMemberCasing());
            var handler = CreateHandler();
            if (handler != null)
                builder.Services.AddDbContext<TestDbContext>(o => o.UseDynData(setting, handler));
            else
                builder.Services.AddDbContext<TestDbContext>(o => o.UseDynData(setting));
            builder.Services.AddDynDataApi<TestDbContext>(Table);
            builder.Services.AddDynDataApi<TestDbContext, TestTemplate>(Template);
            builder.Services.AddDynDataApi<TestApiAuth, TestDbContext, TestTemplate>(Auth);
            ConfigureServices(builder.Services);

            app = builder.Build();
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                db.Database.EnsureCreated();
                db.Seed();
            }

            // The test server hands unhandled exceptions to the caller. A real server answers 500,
            // so do the same here.
            app.Use(async (context, next) =>
            {
                try
                {
                    await next();
                }
                catch (Exception) when (!context.Response.HasStarted)
                {
                    context.Response.Clear();
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                }
            });
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();

            Client = app.GetTestClient();
            Client.DefaultRequestHeaders.Add(TestAuthHandler.Header, "tester");
            AnonymousClient = app.GetTestClient();
        }

        public async Task DisposeAsync()
        {
            Client?.Dispose();
            AnonymousClient?.Dispose();
            if (app != null)
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }
            SqliteConnection.ClearAllPools();
            try
            {
                if (dbPath != null && File.Exists(dbPath))
                    File.Delete(dbPath);
            }
            catch (IOException)
            {
            }
        }

        /// <summary>A service scope with its own DbContext, for tests that work on the context directly.</summary>
        public IServiceScope CreateScope(out TestDbContext db)
        {
            var scope = app.Services.CreateScope();
            db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            return scope;
        }

        /// <summary>Runs an action against the database, outside of the API.</summary>
        public T WithDb<T>(Func<TestDbContext, T> action)
        {
            using (var scope = app.Services.CreateScope())
                return action(scope.ServiceProvider.GetRequiredService<TestDbContext>());
        }
    }

    /// <summary>One host shared by every test class that only reads.</summary>
    [CollectionDefinition(Name)]
    public class ReadOnlyApiCollection : ICollectionFixture<ApiFixture>
    {
        public const string Name = "Read-only API";
    }

    /// <summary>Test data: the route name of each controller variant.</summary>
    public static class Controllers
    {
        public static IEnumerable<object[]> All => new[] { new object[] { ApiFixture.Table }, new object[] { ApiFixture.Template }, new object[] { ApiFixture.Auth } };
        public static IEnumerable<object[]> WithTemplate => new[] { new object[] { ApiFixture.Template }, new object[] { ApiFixture.Auth } };
    }

    /// <summary>The same host with DynDataOptions.MaxPageSize switched on.</summary>
    public class MaxPageSizeFixture : ApiFixture
    {
        public const int MaxPageSize = 10;

        protected override void ConfigureServices(IServiceCollection services)
        {
            services.Configure<DynDataOptions>(o => o.MaxPageSize = MaxPageSize);
        }
    }

    public class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "Test";
        public const string Header = "X-User";

        public TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(Header, out var user))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, user.ToString()) }, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    public static class HttpClientExtensions
    {
        public static Task<HttpResponseMessage> PostJsonAsync(this HttpClient client, string url, object body)
        {
            var json = body as string ?? JToken.FromObject(body).ToString();
            return client.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));
        }

        public static Task<HttpResponseMessage> PostFormAsync(this HttpClient client, string url, params (string Key, string Value)[] fields)
        {
            return client.PostAsync(url, new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value))));
        }

        /// <summary>Reads the body as JSON. Dates stay strings, so tests see them as they are on the wire.</summary>
        public static async Task<JToken> ReadJsonAsync(this HttpResponseMessage response)
        {
            var text = await response.Content.ReadAsStringAsync();
            using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None })
                return JToken.ReadFrom(reader);
        }

        /// <summary>Asserts 200 and reads the body as JSON.</summary>
        public static async Task<JToken> OkJsonAsync(this Task<HttpResponseMessage> request)
        {
            var response = await request;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.ReadJsonAsync();
        }

        public static int[] Ids(this JToken items, string keyName)
        {
            return items.Select(t => t.Value<int>(keyName)).ToArray();
        }

        public static string[] Keys(this JToken token)
        {
            return ((JObject)token).Properties().Select(p => p.Name).ToArray();
        }

        public static string MediaType(this HttpResponseMessage response)
        {
            return response.Content.Headers.ContentType?.MediaType;
        }
    }
}
