using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace a2n.DynData
{
    /// <summary>
    /// Options for the DynData API endpoints.
    /// Configure with <c>services.Configure&lt;DynDataOptions&gt;(o => ...)</c>.
    /// </summary>
    public class DynDataOptions
    {
        /// <summary>
        /// Largest number of rows a single <c>list</c>, <c>dropdown</c> or <c>datatable</c>
        /// request may return. Larger requests, and the DataTables "all rows" request
        /// (<c>length = -1</c>), are reduced to this value. Exports are not affected.
        /// The default is 0, which means no limit: requests behave as in earlier versions
        /// until an application opts in by setting a value.
        /// </summary>
        public int MaxPageSize { get; set; } = 0;
    }

    internal static class DynDataRequestGuard
    {
        private static int GetMaxPageSize(IServiceProvider provider)
        {
            var options = provider?.GetService<IOptions<DynDataOptions>>()?.Value;
            return options != null ? options.MaxPageSize : 0;
        }

        // A page size of zero or less is replaced by this default when the page is built
        // (see ToPagingResult), so that is the value to compare with the limit.
        private const int DefaultPageSize = 20;

        public static int ClampPageSize(IServiceProvider provider, int pageSize)
        {
            var max = GetMaxPageSize(provider);
            if (max <= 0)
                return pageSize;
            var effective = pageSize > 0 ? pageSize : DefaultPageSize;
            return effective > max ? max : pageSize;
        }

        public static void ClampLength(IServiceProvider provider, DataTableJSRequest req)
        {
            var max = GetMaxPageSize(provider);
            if (max <= 0 || req == null)
                return;
            // -1 asks for every row, any other value of zero or less means the default page size
            var effective = req.length == -1 ? int.MaxValue : req.length > 0 ? req.length : DefaultPageSize;
            if (effective > max)
                req.length = max;
        }
    }
}
