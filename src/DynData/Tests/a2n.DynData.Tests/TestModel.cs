using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace a2n.DynData.Tests
{
    // A small, fixed model. The API exposes each entity under its class name
    // ("Category", "Product", "Supplier").

    public class Category
    {
        [Key]
        public int CategoryId { get; set; }
        [Required]
        public string CategoryName { get; set; }
        public string Description { get; set; }
    }

    public class Product
    {
        [Key]
        public int ProductId { get; set; }
        [Required]
        public string ProductName { get; set; }
        public int? CategoryId { get; set; }
        public double? UnitPrice { get; set; }
        public bool Discontinued { get; set; }
        public DateTime? CreatedOn { get; set; }

        [ForeignKey(nameof(CategoryId))]
        public virtual Category Category { get; set; }
    }

    public class Supplier
    {
        [Key]
        public int SupplierId { get; set; }
        public string CompanyName { get; set; }
    }

    public class TestDbContext : DynDbContext
    {
        public const int CategoryCount = 5;
        public const int ProductCount = 57;
        public const int SupplierCount = 3;

        public TestDbContext()
        {
        }
        public TestDbContext(DbContextOptions<TestDbContext> options)
            : base(options)
        {
        }

        public virtual DbSet<Category> Categories { get; set; }
        public virtual DbSet<Product> Products { get; set; }
        public virtual DbSet<Supplier> Suppliers { get; set; }

        /// <summary>
        /// Products 1..57. Product n: name "Product nn", category ((n - 1) % 5) + 1, price n * 1.5,
        /// discontinued when n is a multiple of 10, no price for 7, 27 and 47.
        /// </summary>
        public void Seed()
        {
            string[] categoryNames = { "Beverages", "Condiments", "Dairy", "Grains", "Seafood" };
            for (int i = 0; i < CategoryCount; i++)
                Categories.Add(new Category { CategoryId = i + 1, CategoryName = categoryNames[i], Description = $"{categoryNames[i]} description" });
            for (int n = 1; n <= ProductCount; n++)
            {
                Products.Add(new Product
                {
                    ProductId = n,
                    ProductName = $"Product {n:00}",
                    CategoryId = ((n - 1) % CategoryCount) + 1,
                    UnitPrice = n % 20 == 7 ? null : n * 1.5,
                    Discontinued = n % 10 == 0,
                    CreatedOn = new DateTime(2024, 1, 1).AddDays(n)
                });
            }
            for (int i = 1; i <= SupplierCount; i++)
                Suppliers.Add(new Supplier { SupplierId = i, CompanyName = $"Supplier {i}" });
            SaveChanges();
        }
    }

    /// <summary>
    /// Query templates: "vProduct" is a read-only projection joined with its category, "vCategory"
    /// is a projection with a primary key that is written through the Category table.
    /// </summary>
    public class TestTemplate : QueryTemplate<TestDbContext>
    {
        public TestTemplate()
        {
            AddQuery("vProduct", (db, provider) =>
                from p in db.Products
                join c in db.Categories on p.CategoryId equals c.CategoryId
                select new { p.ProductId, p.ProductName, c.CategoryName, p.UnitPrice });
            AddQuery("vCategory", typeof(Category), (db, provider) =>
                from c in db.Categories
                select new { c.CategoryId, c.CategoryName },
                meta =>
                {
                    if (meta.FieldName == nameof(Category.CategoryId))
                        meta.IsPrimaryKey = true;
                });
        }
    }

    /// <summary>
    /// Denies the "Supplier" view, a view name that does not exist ("Hidden"), and deleting a
    /// Category. Everything else is allowed.
    /// </summary>
    public class TestApiAuth : IDynDataAPIAuth
    {
        public const string DeniedView = "Supplier";
        public const string DeniedUnknownView = "Hidden";

        public bool IsAllowed(HttpContext context, string controllerName, DynDbContext db, DynDataAPIMethod method, string viewName)
        {
            if (viewName == DeniedView || viewName == DeniedUnknownView)
                return false;
            if (method == DynDataAPIMethod.Delete && viewName == nameof(Category))
                return false;
            return true;
        }
        public void ApplyRequest(HttpContext context, DynDbContext db, string ViewName, DataTableJSRequest req)
        {
        }
        public void ApplyRequest(HttpContext context, DynDbContext db, string ViewName, DataTableJSExportRequest req)
        {
        }
    }
}
