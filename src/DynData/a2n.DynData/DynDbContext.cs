using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Collections.Concurrent;

namespace a2n.DynData
{
    public abstract class DynDbContext : DbContext
    {
        public event EventHandler<EventArgs> OnMetadataPopulated;
        private static readonly object lockObj = new object();
        private static readonly ConcurrentDictionary<Type, Dictionary<string, Type>> dicTables;
        private static readonly ConcurrentDictionary<Type, Dictionary<string, Metadata[]>> dicMetadata;

        // Keyed by (context type, entity type): the cached property belongs to one context type,
        // and two contexts may expose the same entity class.
        private static readonly ConcurrentDictionary<(Type, Type), PropertyInfo> dicDBSetPropertyInfo = new ConcurrentDictionary<(Type, Type), PropertyInfo>();
        private static readonly ConcurrentDictionary<Type, MethodInfo> dicGetDBSetMethods = new ConcurrentDictionary<Type, MethodInfo>();
        private static readonly ConcurrentDictionary<Type, MethodInfo> dicAsQueryableMethods = new ConcurrentDictionary<Type, MethodInfo>();

        public DatabaseServer DBSetting { get; set; }
#if !DISABLE_MYSQL
        public ServerVersion MySqlVersion { get; set; }
#endif
        public DynDbContextEventHandler Handler { get; internal set; }

        public DynDbContext()
        {
        }
        public DynDbContext(DatabaseServer DBSetting)
        {
            this.DBSetting = DBSetting;
            //var opt = new DynDataNetOptionsExtension();
            //opt.DBSetting = DBSetting;
        }
        protected DynDbContext(DbContextOptions options)
            : base(options)
        {
            var ext = options.FindExtension<DynDataNetOptionsExtension>();
            if (ext != null)
            {
                this.Handler = ext.Handler;
                this.DBSetting = ext.DBSetting;
            }
        }

        static DynDbContext()
        {
            dicTables = new ConcurrentDictionary<Type, Dictionary<string, Type>>();
            dicMetadata = new ConcurrentDictionary<Type, Dictionary<string, Metadata[]>>();
        }

        public void PopulateMetadata()
        {
            var dbCtxtType = this.GetType();
            lock (lockObj)
            {
                if (dicTables.ContainsKey(dbCtxtType))
                    return;
                var tableTypes = new Dictionary<string, Type>();
                var metadataTypes = new Dictionary<string, Metadata[]>();
                var tableTypeArr = dbCtxtType.GetProperties().Where(t => t.PropertyType.IsGenericType && t.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
                                    .Select(t => t.PropertyType.GetGenericArguments()[0]).ToArray();
                foreach (var tableType in tableTypeArr)
                {
                    tableTypes.Add(tableType.Name.ToString(), tableType);
                    var meta = GetEntityType(tableType);
                    var metaProps = meta.GetProperties();
                    var propArr = tableType.GetProperties();

                    List<Metadata> metadataLst = new List<Metadata>();
                    foreach (var p in propArr)
                    {
                        var mProp = metaProps.Where(t => t.PropertyInfo == p).FirstOrDefault();
                        if (mProp != null)
                        {
                            if (Handler != null)
                                metadataLst.Add(new Metadata(mProp, Handler.OnMetaGenerated));
                            else
                                metadataLst.Add(new Metadata(mProp));
                        }
                    }
                    metadataTypes.Add(tableType.Name.ToString(), metadataLst.ToArray());
                }


                // Order matters: readers check dicTables without taking the lock and then read
                // dicMetadata, so the metadata has to be in place before the tables are published.
                dicMetadata.TryAdd(dbCtxtType, metadataTypes);
                dicTables.TryAdd(dbCtxtType, tableTypes);
            }
            OnMetadataPopulated?.Invoke(this, new EventArgs());
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            if (!optionsBuilder.IsConfigured)
            {
                optionsBuilder.UseDynData(DBSetting);
            }
            else
            {
                var extension = optionsBuilder.Options.FindExtension<DynDataNetOptionsExtension>();
                if (extension != null)
                {
                    this.DBSetting = extension.DBSetting;
                    this.Handler = extension.Handler;
                }
            }
        }


        private static readonly System.Text.RegularExpressions.Regex ValidViewNameRegex = new System.Text.RegularExpressions.Regex(@"^[a-zA-Z_][a-zA-Z0-9_]*$", System.Text.RegularExpressions.RegexOptions.Compiled);

        public static bool IsValidViewName(string viewName)
        {
            return !string.IsNullOrWhiteSpace(viewName) && ValidViewNameRegex.IsMatch(viewName);
        }

        public string[] GetAllTableViewNames()
        {
            var dbCtxtType = this.GetType();
            if (!dicTables.ContainsKey(dbCtxtType))
                PopulateMetadata();
            return dicTables[dbCtxtType].Keys.ToArray();
        }
        public Type GetTableType(string tableName)
        {
            var dbCtxtType = this.GetType();
            if (!dicTables.ContainsKey(dbCtxtType))
                PopulateMetadata();
            var dicTable = dicTables[dbCtxtType];
            if (dicTable.ContainsKey(tableName))
                return dicTable[tableName];
            else
                return null;
        }

        public DbSet<T> GetDBSet<T>()
            where T : class, new()
        {
            var type = typeof(T);
            var pi = dicDBSetPropertyInfo.GetOrAdd((this.GetType(), type), (x) =>
            {
                return x.Item1.GetProperties().Where(t => t.PropertyType.IsGenericType)
                    .Select(t => new { pi = t, args = t.PropertyType.GetGenericArguments() })
                    .Where(t => t.args[0] == x.Item2)
                    .Select(t => t.pi).FirstOrDefault();
            });
            if (pi == null)
                return null;
            return (DbSet<T>)pi.GetValue(this);
        }
        public object GetDBSet(Type type)
        {
            var mtd = dicGetDBSetMethods.GetOrAdd(type, t =>
                this.GetType().GetMethod("GetDBSet", new Type[] { }).MakeGenericMethod(t));
            return mtd.Invoke(this, null);
        }
        public IQueryable<dynamic> GetQueryable(Type type)
        {
            var obj = GetDBSet(type);
            var asQueryableMtd = dicAsQueryableMethods.GetOrAdd(type, t =>
            {
                var dbsetType = typeof(DbSet<>).MakeGenericType(t);
                return dbsetType.GetMethod("AsQueryable", new Type[0]);
            });
            return asQueryableMtd.Invoke(obj, null) as IQueryable<dynamic>;
        }
        public IQueryable<dynamic> GetQueryable(string tableName)
        {
            var tableType = GetTableType(tableName);
            if (tableType == null)
                throw new Exception($"Table {tableName} not found");
            return GetQueryable(tableType);
        }

        public string[] GetPKNames<T>()
            where T : class, new()
        {
            var dbCtxtType = this.GetType();
            if (!dicTables.ContainsKey(dbCtxtType))
                PopulateMetadata();

            var metadataArr = dicMetadata[dbCtxtType][typeof(T).Name];
            return metadataArr.Where(t => t.IsPrimaryKey).Select(t => t.FieldName).ToArray();
        }
        public string[] GetPKNames(Type tp)
        {
            var dbCtxtType = this.GetType();
            if (!dicTables.ContainsKey(dbCtxtType))
                PopulateMetadata();
            var metadataArr = dicMetadata[dbCtxtType][tp.Name];
            return metadataArr.Where(t => t.IsPrimaryKey).Select(t => t.FieldName).ToArray();
        }
        public PropertyInfo[] GetPKProperties<T>()
            where T : class, new()
        {
            var dbCtxtType = this.GetType();
            if (!dicTables.ContainsKey(dbCtxtType))
                PopulateMetadata();

            var metadataArr = dicMetadata[dbCtxtType][typeof(T).Name];
            return metadataArr.Where(t => t.IsPrimaryKey).Select(t => t.PropertyInfo).ToArray();
        }

        public PropertyInfo[] GetProperties(string tableName)
        {
            var dbCtxtType = this.GetType();
            if (!dicTables.ContainsKey(dbCtxtType))
                PopulateMetadata();

            var dicTable = dicTables[dbCtxtType];
            if (dicTable.ContainsKey(tableName))
                return dicMetadata[dbCtxtType][tableName].Select(t => t.PropertyInfo).ToArray();
            else
                return null;
        }
        public PropertyInfo[] GetProperties<T>()
        {
            var tableName = typeof(T).Name;
            var dbCtxtType = this.GetType();
            if (!dicTables.ContainsKey(dbCtxtType))
                PopulateMetadata();

            var dicTable = dicTables[dbCtxtType];
            if (dicTable.ContainsKey(tableName))
                return dicMetadata[dbCtxtType][typeof(T).Name].Select(t => t.PropertyInfo).ToArray();
            else
                return null;
        }

        public Metadata[] GetMetadata(string tableName)
        {
            var dbCtxtType = this.GetType();
            if (!dicTables.ContainsKey(dbCtxtType))
                PopulateMetadata();

            var dicTable = dicTables[dbCtxtType];
            if (dicTable.ContainsKey(tableName))
                return dicMetadata[dbCtxtType][tableName];
            else
                return null;
        }
        public Metadata[] GetMetadata<T>()
        {
            var tableName = typeof(T).Name;
            var dbCtxtType = this.GetType();
            if (!dicTables.ContainsKey(dbCtxtType))
                PopulateMetadata();

            var dicTable = dicTables[dbCtxtType];
            if (dicTable.ContainsKey(tableName))
                return dicMetadata[dbCtxtType][tableName];
            else
                return null;
        }

        public Microsoft.EntityFrameworkCore.Metadata.IEntityType GetEntityType<T>()
            where T : class, new()
        {
            return this.Model.FindEntityType(typeof(T));
        }
        public Microsoft.EntityFrameworkCore.Metadata.IEntityType GetEntityType(Type tableType)
        {
            return this.Model.FindEntityType(tableType);
        }

        public object FindByKey(string tableName, string jsonKeyValues)
        {
            return FindByKey(tableName, JObject.Parse(jsonKeyValues));
        }
        public object FindByKey(string tableName, System.Text.Json.JsonElement keyValues)
        {
            return FindByKey(tableName, JObject.Parse(keyValues.ToString()));
        }
        public object FindByKey(string tableName, JObject jKey)
        {
            if (jKey == null)
                throw new ArgumentNullException(nameof(jKey));
            if (jKey.Properties().Count() == 0)
                return null;
            var tableType = this.GetTableType(tableName);
            if (tableType == null)
                throw new Exception("Table not found");
            return FindByKey(tableType, jKey);
        }
        public object FindByKey(Type tableType, JObject jKey)
        {
            if (tableType == null)
                throw new ArgumentNullException(nameof(tableType));
            if (jKey == null)
                throw new ArgumentNullException(nameof(jKey));
            if (jKey.Properties().Count() == 0)
                return null;

            return this.Find(tableType, GetKeyValues(tableType, jKey));
        }

        /// <summary>Asynchronous version of <see cref="FindByKey(string, JObject)"/>.</summary>
        public Task<object> FindByKeyAsync(string tableName, JObject jKey, CancellationToken cancellationToken = default)
        {
            if (jKey == null)
                throw new ArgumentNullException(nameof(jKey));
            if (jKey.Properties().Count() == 0)
                return Task.FromResult<object>(null);
            var tableType = this.GetTableType(tableName);
            if (tableType == null)
                throw new Exception("Table not found");
            return FindByKeyAsync(tableType, jKey, cancellationToken);
        }
        /// <summary>Asynchronous version of <see cref="FindByKey(Type, JObject)"/>.</summary>
        public async Task<object> FindByKeyAsync(Type tableType, JObject jKey, CancellationToken cancellationToken = default)
        {
            if (tableType == null)
                throw new ArgumentNullException(nameof(tableType));
            if (jKey == null)
                throw new ArgumentNullException(nameof(jKey));
            if (jKey.Properties().Count() == 0)
                return null;

            return await this.FindAsync(tableType, GetKeyValues(tableType, jKey), cancellationToken);
        }

        // The primary key values of jKey, in the order of the key properties.
        private object[] GetKeyValues(Type tableType, JObject jKey)
        {
            PropertyInfo[] pkPropArr = null;
            pkPropArr = this.GetMetadata(tableType.Name).Where(t => t.IsPrimaryKey).Select(t => t.PropertyInfo).ToArray();
            return pkPropArr.Where(t => jKey.ContainsKey(t.Name)).Select(t => jKey[t.Name].ToObject(t.PropertyType)).ToArray();
        }

        public object[] Create(string tableName, string jsonValue)
        {
            var token = JToken.Parse(jsonValue);
            return Create(tableName, token);
        }
        public object[] Create(string tableName, System.Text.Json.JsonElement value)
        {
            var token = JToken.Parse(value.ToString());
            return Create(tableName, token);
        }
        public object[] Create(string tableName, JToken value)
        {
            var valueType = GetTableType(tableName);
            if (valueType == null)
                throw new Exception($"Table {tableName} not found");
            if (value.Type == JTokenType.Array)
            {
                var dataArr = value.ToObject(valueType.MakeArrayType()) as object[];

                if (Handler != null && !Handler.OnBeforeCreate(this, valueType, dataArr))
                    return null;
                AddRange(dataArr);
                return dataArr;
            }
            else
            {
                var data = value.ToObject(valueType);
                if (Handler != null && !Handler.OnBeforeCreate(this, valueType, data))
                    return null;
                Add(data);
                return new object[] { data };
            }
        }
        public object[] Create(string tableName, JObject value)
        {
            var valueType = GetTableType(tableName);
            if (valueType == null)
                throw new Exception($"Table {tableName} not found");
            var data = value.ToObject(valueType);
            if (Handler != null && !Handler.OnBeforeCreate(this, valueType, data))
                return null;
            Add(data);
            return new object[] { data };
        }

        public object[] Update(string tableName, string jsonValue)
        {
            var token = JToken.Parse(jsonValue);
            return Update(tableName, token);
        }
        public object[] Update(string tableName, System.Text.Json.JsonElement value)
        {
            var token = JToken.Parse(value.ToString());
            return Update(tableName, token);
        }
        public object[] Update(string tableName, JToken value)
        {
            List<object> result = new List<object>();
            var valueType = GetTableType(tableName);
            if (valueType == null)
                throw new Exception($"Table {tableName} not found");
            var metaArr = GetMetadata(tableName);
            var jobjArr = ToUpdateRows(valueType, value);
            for (int i = 0; i < jobjArr.Length; i++)
            {
                var jObj = jobjArr[i];
                var oldData = FindByKey(valueType, jObj);
                if (ApplyUpdate(valueType, metaArr, oldData, jObj))
                    result.Add(oldData);
            }
            return result.ToArray();
        }
        /// <summary>
        /// Asynchronous version of <see cref="Update(string, JToken)"/>. Like that method it only
        /// changes the tracked entities: call SaveChangesAsync afterwards.
        /// </summary>
        public async Task<object[]> UpdateAsync(string tableName, JToken value, CancellationToken cancellationToken = default)
        {
            List<object> result = new List<object>();
            var valueType = GetTableType(tableName);
            if (valueType == null)
                throw new Exception($"Table {tableName} not found");
            var metaArr = GetMetadata(tableName);
            var jobjArr = ToUpdateRows(valueType, value);
            for (int i = 0; i < jobjArr.Length; i++)
            {
                var jObj = jobjArr[i];
                var oldData = await FindByKeyAsync(valueType, jObj, cancellationToken);
                if (ApplyUpdate(valueType, metaArr, oldData, jObj))
                    result.Add(oldData);
            }
            return result.ToArray();
        }

        // One JObject per row of an update payload (an object or an array of objects).
        // The payload is also converted to the entity type, so one that does not fit is rejected.
        private static JObject[] ToUpdateRows(Type valueType, JToken value)
        {
            if (value.Type == JTokenType.Array)
            {
                value.ToObject(valueType.MakeArrayType());
                return (value as JArray).Select(t => t as JObject).ToArray();
            }
            else
            {
                value.ToObject(valueType);
                return new JObject[] { value as JObject };
            }
        }

        // Copies the fields present in jObj to the entity. Returns false when the event handler
        // cancelled the update of this row.
        private bool ApplyUpdate(Type valueType, Metadata[] metaArr, object oldData, JObject jObj)
        {
            if (oldData == null)
                throw new Exception($"Data {jObj.ToString()} not found");

            if (Handler != null && !Handler.OnBeforeUpdate(this, valueType, oldData, jObj))
                return false;

            var modifiedPropArr = metaArr.Where(t => !t.IsPrimaryKey && jObj.ContainsKey(t.FieldName)).Select(t => t.PropertyInfo).ToArray();
            foreach (var modifiedProp in modifiedPropArr)
            {
                object newValue = jObj[modifiedProp.Name];
                if (newValue != null)
                    modifiedProp.SetValue(oldData, jObj[modifiedProp.Name].ToObject(modifiedProp.PropertyType));
                else
                    modifiedProp.SetValue(oldData, null);
            }
            Handler?.OnAfterUpdate(this, valueType, oldData);
            return true;
        }
        public object Update(string tableName, JObject value)
        {
            var valueType = GetTableType(tableName);
            var oldData = FindByKey(valueType, value);
            var metaArr = GetMetadata(tableName);
            if (oldData == null)
                throw new Exception($"Data {value.ToString()} not found");

            if (Handler != null && !Handler.OnBeforeUpdate(this, valueType, oldData, value))
                return null;

            var modifiedPropArr = metaArr.Where(t => !t.IsPrimaryKey && value.ContainsKey(t.FieldName)).Select(t => t.PropertyInfo).ToArray();
            foreach (var modifiedProp in modifiedPropArr)
            {
                object newValue = value[modifiedProp.Name];
                if (newValue != null)
                    modifiedProp.SetValue(oldData, value[modifiedProp.Name].ToObject(modifiedProp.PropertyType));
                else
                    modifiedProp.SetValue(oldData, null);
            }
            Handler?.OnAfterUpdate(this, valueType, oldData);
            return oldData;
        }



        public object[] Delete(string tableName, string jsonKeyValues)
        {
            var token = JToken.Parse(jsonKeyValues);
            return Delete(tableName, token);
        }
        public object[] Delete(string tableName, System.Text.Json.JsonElement keyValues)
        {
            var token = JToken.Parse(keyValues.ToString());
            return Delete(tableName, token);
        }
        public object[] Delete(string tableName, JToken jKey)
        {
            List<object> result = new List<object>();
            var valueType = GetTableType(tableName);
            if (valueType == null)
                throw new Exception($"Table {tableName} not found");
            var jobjArr = ToDeleteRows(jKey);
            for (int i = 0; i < jobjArr.Length; i++)
            {
                var jObj = jobjArr[i];
                var oldData = FindByKey(valueType, jObj);
                if (ApplyDelete(valueType, oldData, jObj))
                    result.Add(oldData);
            }
            return result.ToArray();
        }
        /// <summary>
        /// Asynchronous version of <see cref="Delete(string, JToken)"/>. Like that method it only
        /// marks the tracked entities as deleted: call SaveChangesAsync afterwards.
        /// </summary>
        public async Task<object[]> DeleteAsync(string tableName, JToken jKey, CancellationToken cancellationToken = default)
        {
            List<object> result = new List<object>();
            var valueType = GetTableType(tableName);
            if (valueType == null)
                throw new Exception($"Table {tableName} not found");
            var jobjArr = ToDeleteRows(jKey);
            for (int i = 0; i < jobjArr.Length; i++)
            {
                var jObj = jobjArr[i];
                var oldData = await FindByKeyAsync(valueType, jObj, cancellationToken);
                if (ApplyDelete(valueType, oldData, jObj))
                    result.Add(oldData);
            }
            return result.ToArray();
        }

        // One JObject per row of a delete payload (a key object or an array of key objects).
        private static JObject[] ToDeleteRows(JToken jKey)
        {
            if (jKey.Type == JTokenType.Array)
                return (jKey as JArray).Select(t => t as JObject).ToArray();
            else
                return new JObject[] { jKey as JObject };
        }

        // Marks the entity as deleted. Returns false when the event handler cancelled the delete
        // of this row.
        private bool ApplyDelete(Type valueType, object oldData, JObject jObj)
        {
            if (oldData == null)
                throw new Exception($"Data {jObj.ToString()} not found");

            if (Handler != null && !Handler.OnBeforeDelete(this, valueType, oldData))
                return false;

            Remove(oldData);
            return true;
        }
        public object Delete(string tableName, JObject jKey)
        {
            var valueType = GetTableType(tableName);
            var oldData = FindByKey(valueType, jKey);
            if (oldData == null)
                throw new Exception($"Data {jKey.ToString()} not found");
            if (Handler != null && !Handler.OnBeforeDelete(this, valueType, oldData))
                return null;
            Remove(oldData);
            return oldData;
        }

        public IQueryable<dynamic> Query(string tableName, params ExpressionRule[] rules)
        {
            if (string.IsNullOrWhiteSpace(tableName))
                throw new ArgumentNullException(nameof(tableName));
            var tableType = GetTableType(tableName);
            if (tableType == null)
                throw new Exception($"Table {tableName} not found");
            var propArr = GetProperties(tableName);
            var qry = GetQueryable(tableType);
            if (rules == null || rules.Length == 0 || (rules.Length == 1 && rules[0] == null))
                return qry;

            foreach (var rule in rules)
                rule.ValidatePropertyType(propArr);
            var whereExp = ExpressionBuilder.Build(tableType, rules);


            return qry.Where(whereExp, tableType);
        }

    }
}
