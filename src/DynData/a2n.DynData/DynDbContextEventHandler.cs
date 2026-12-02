using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace a2n.DynData
{
    public abstract class DynDbContextEventHandler
    {
        public virtual string[] AvailableExportFormats => new string[] { "csv", "xlsx" };
        public virtual void OnMetaGenerated(Metadata meta)
        {
        }
        public virtual bool OnBeforeCreate(DynDbContext db, Type valueType, object value)
        {
            return true;
        }
        public virtual bool OnBeforeUpdate(DynDbContext db, Type valueType, object originalValue, JObject valueToModified)
        {
            return true;
        }
        public virtual void OnAfterUpdate(DynDbContext db, Type valueType, object modifiedValue)
        {
        }
        public virtual bool OnBeforeDelete(DynDbContext db, Type valueType, object value)
        {
            return true;
        }
        public virtual void OnExport(string format, string viewName,
           Type valueType, Metadata[] metadataArr,
           IQueryable<dynamic> qry,
           out byte[] buffer, out string mimeType, out string fileName)
        {
            DefaultExport.OnExport(format, viewName, valueType, metadataArr, qry, out buffer, out mimeType, out fileName);
        }

        /// <summary>
        /// Called by the export endpoints. Override this method to produce the file asynchronously.
        /// A handler that overrides <see cref="OnExport"/> keeps working without changes: this
        /// method calls it. Without an override of either method the default export runs, and
        /// reads the rows asynchronously.
        /// </summary>
        public virtual Task<DynDataExportResult> OnExportAsync(string format, string viewName,
           Type valueType, Metadata[] metadataArr,
           IQueryable<dynamic> qry, CancellationToken cancellationToken)
        {
            if (overridesOnExport.GetOrAdd(GetType(), OverridesOnExport))
            {
                OnExport(format, viewName, valueType, metadataArr, qry, out var buffer, out var mimeType, out var fileName);
                return Task.FromResult(new DynDataExportResult(buffer, mimeType, fileName));
            }
            return DefaultExport.OnExportAsync(format, viewName, valueType, metadataArr, qry, cancellationToken);
        }

        private static readonly ConcurrentDictionary<Type, bool> overridesOnExport = new ConcurrentDictionary<Type, bool>();
        private static readonly Type[] onExportParameters =
        {
            typeof(string), typeof(string), typeof(Type), typeof(Metadata[]), typeof(IQueryable<object>),
            typeof(byte[]).MakeByRefType(), typeof(string).MakeByRefType(), typeof(string).MakeByRefType()
        };
        private static bool OverridesOnExport(Type handlerType)
        {
            var method = handlerType.GetMethod(nameof(OnExport), onExportParameters);
            return method != null && method.DeclaringType != typeof(DynDbContextEventHandler);
        }
    }
}
