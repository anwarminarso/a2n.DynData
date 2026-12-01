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

        public static int ClampPageSize(IServiceProvider provider, int pageSize)
        {
            var max = GetMaxPageSize(provider);
            return max > 0 && pageSize > max ? max : pageSize;
        }

        public static void ClampLength(IServiceProvider provider, DataTableJSRequest req)
        {
            var max = GetMaxPageSize(provider);
            if (max > 0 && req != null && (req.length == -1 || req.length > max))
                req.length = max;
        }
    }
}
