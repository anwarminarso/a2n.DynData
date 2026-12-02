using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;
using System.Linq;
using System.Threading.Tasks;
using System;
using System.Linq.Expressions;
using Newtonsoft.Json;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Cors;



namespace a2n.DynData
{
    [ApiController]
    [Authorize]
    //[EnableCors("DynData")]
    [Route("/dyndata/[controller]")]
    public class DynDataController<TDbContext> : ControllerBase, IActionFilter
        where TDbContext : DynDbContext, new()
    {
        private readonly ILogger<DynDataController<TDbContext>> logger;
        private readonly TDbContext db;
        private readonly IServiceProvider provider;
        public DynDataController(ILogger<DynDataController<TDbContext>> logger, TDbContext db, IServiceProvider provider)
        {
            this.logger = logger;
            this.db = db;
            this.provider = provider;
        }

        // Cancels reads and exports when the caller disconnects. Deliberately not passed to
        // SaveChangesAsync: a write that has started completes even when the caller goes away,
        // as it always did.
        private CancellationToken RequestAborted => HttpContext?.RequestAborted ?? CancellationToken.None;

        private bool HasView(string viewName)
        {
            return !string.IsNullOrEmpty(viewName) && db.GetTableType(viewName) != null;
        }

        // Unknown view names are answered with 404 before the action runs.
        void IActionFilter.OnActionExecuting(ActionExecutingContext context)
        {
            if (context.RouteData.Values.TryGetValue("viewName", out var viewName) && !HasView(viewName as string))
                context.Result = NotFound();
        }
        void IActionFilter.OnActionExecuted(ActionExecutedContext context)
        {
        }

        [Route("viewNames")]
        [HttpPost]
        [HttpGet]
        public virtual string[] GetAllViewNames()
        {
            return db.GetAllTableViewNames().OrderBy(t => t).ToArray();
        }


        [Route("{viewName}/datatable")]
        [HttpPost]
        public virtual async Task<DataTableJSResponse> GetDataTable(string viewName, [FromForm] DataTableJSRequest req)
        {
            IQueryable<dynamic> qry = null;
            Type valueType = db.GetTableType(viewName);
            Metadata[] metaArr = null;


            if (valueType != null)
            {
                metaArr = db.GetMetadata(viewName);
                qry = (db.GetQueryable(valueType) as IQueryable<dynamic>).AsNoTrackingDynamic();
            }
            if (qry != null)
            {
                DynDataRequestGuard.ClampLength(provider, req);
                var page = await req.ToPagingResultAsync(qry, valueType, metaArr);
                var resp = new DataTableJSResponse(req, page);
                return resp;
            }
            else
                return new DataTableJSResponse(req, new PagingResult<dynamic>());
        }



        [Route("{viewName}/datatable/export")]
        [HttpPost]
        public virtual async Task<IActionResult> ExportDataTable(string viewName, [FromForm] DataTableJSExportRequest req)
        {
            string format = string.Empty;
            if (string.IsNullOrEmpty(req.format))
                format = "csv";
            else
                format = req.format;
            IQueryable<dynamic> qry = null;
            Type valueType = null;
            Metadata[] metadataArr = null;

            valueType = db.GetTableType(viewName);
            if (valueType != null)
            {
                qry = (db.GetQueryable(valueType) as IQueryable<dynamic>).AsNoTrackingDynamic();
                metadataArr = db.GetMetadata(viewName);
            }
            if (qry != null)
            {
                qry = req.ToQueryable(qry, valueType, metadataArr);
                format = format.ToLower();
                DynDataExportResult file;
                if (db.Handler != null)
                    file = await db.Handler.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                else
                    file = await DefaultExport.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                if (file != null && file.Buffer != null)
                    return File(file.Buffer, file.MimeType, file.FileName);
                else
                    return NotFound();
            }
            return NotFound();
        }

        [Route("{viewName}/list")]
        [HttpPost]
        public virtual async Task<PagingResult<dynamic>> GetList(string viewName, PagingRequest req)
        {
            IQueryable<dynamic> qry = null;
            qry = db.Query(viewName, req.rules);
            if (qry != null)
            {
                if (!string.IsNullOrEmpty(req.orderBy))
                {
                    var asc = req.ascending.HasValue ? req.ascending.Value : true;
                    qry = qry.OrderBy(req.orderBy, asc);
                }
                return await qry.ToPagingResultAsync(DynDataRequestGuard.ClampPageSize(provider, req.pageSize), req.pageIndex);
            }
            else
                return new PagingResult<dynamic>();
        }

        [Route("{viewName}/export")]
        [HttpPost]
        public virtual async Task<IActionResult> Export(string viewName, ExportRequest req)
        {
            string format = string.Empty;
            if (string.IsNullOrEmpty(req.format))
                format = "csv";
            else
                format = req.format;
            IQueryable<dynamic> qry = null;
            Type valueType = null;
            Metadata[] metadataArr = null;

            valueType = db.GetTableType(viewName);
            if (valueType != null)
            {
                qry = (db.Query(viewName, req.rules) as IQueryable<dynamic>).AsNoTrackingDynamic();
                metadataArr = db.GetMetadata(viewName);
            }
            if (qry != null)
            {
                if (!string.IsNullOrEmpty(req.orderBy))
                {
                    var asc = req.ascending.HasValue ? req.ascending.Value : true;
                    qry = qry.OrderBy(req.orderBy, asc);
                }
                format = format.ToLower();
                DynDataExportResult file;
                if (db.Handler != null)
                    file = await db.Handler.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                else
                    file = await DefaultExport.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                if (file != null && file.Buffer != null)
                    return File(file.Buffer, file.MimeType, file.FileName);
                else
                    return NotFound();
            }
            return NotFound();
        }

        [Route("{viewName}/dropdown")]
        [HttpGet]
        public virtual async Task<PagingResult<dynamic>> GetDropDown(string viewName, string keyField, string labelField, string search, int pageIndex, int pageSize)
        {
            IQueryable<dynamic> qry = null;
            Type valueType = null;
            ExpressionRule rule = null;
            if (!string.IsNullOrEmpty(search))
            {
                rule = new ExpressionRule()
                {
                    IsBracket = false,
                    ReferenceFieldName = labelField,
                    Operator = ExpressionOperator.Contains,
                    CompareFieldValue = search
                };
            }
            valueType = db.GetTableType(viewName);
            qry = db.Query(viewName, rule);
            if (qry != null)
            {
                //return qry.Select(valueType, keyField, labelField).ToPagingResult(pageSize, pageIndex);
                return await qry.ToPagingResultAsync(DynDataRequestGuard.ClampPageSize(provider, pageSize), pageIndex);
            }
            else
                return new PagingResult<dynamic>();
        }


        [Route("{viewName}/read")]
        [HttpPost]
        public virtual async Task<object> ReadRecord(string viewName, JToken data)
        {
            if (data == null)
                return NotFound();
            if (data.Type == JTokenType.Array)
                return NotFound();
            var jObj = data as JObject;
            if (jObj == null)
                return NotFound();
            if (jObj.Properties().Count() == 0)
                return NotFound();
            return await db.FindByKeyAsync(viewName, jObj, RequestAborted);
        }

        [Route("{viewName}/create")]
        [HttpPost]
        public virtual async Task<object[]> CreateRecord(string viewName, JToken value)
        {
            try
            {
                var dataArr = db.Create(viewName, value);
                await db.SaveChangesAsync();
                return dataArr;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error creating record in {ViewName}", viewName);
                throw;
            }
        }

        [Route("{viewName}/update")]
        [HttpPost]
        public virtual async Task<object[]> UpdateRecord(string viewName, JToken value)
        {
            try
            {
                var results = await db.UpdateAsync(viewName, value);
                await db.SaveChangesAsync();
                return results;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error updating record in {ViewName}", viewName);
                throw;
            }
        }

        [Route("{viewName}/delete")]
        [HttpPost]
        public virtual async Task<object[]> DeleteRecord(string viewName, JToken value)
        {
            try
            {
                var results = await db.DeleteAsync(viewName, value);
                await db.SaveChangesAsync();
                return results;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error deleting record in {ViewName}", viewName);
                throw;
            }
        }

        [Route("{viewName}/metadata")]
        [HttpPost]
        [HttpGet]
        public virtual MetadataInfo GetMetadata(string viewName)
        {
            Metadata[] results = new Metadata[0];
            string crudTableName = null;
            var tableType = db.GetTableType(viewName);
            if (tableType != null)
            {
                results = db.GetMetadata(viewName);
                crudTableName = tableType.Name;
            }
            else
                results = new Metadata[0];

            return new MetadataInfo()
            {
                viewName = viewName,
                metaData = results,
                crudTableName = crudTableName
            };
        }

        [Route("{viewName}/metadataQB")]
        [HttpPost]
        [HttpGet]
        public virtual MetadataInfo GetMetadataQB(string viewName)
        {
            Type tableType = null;
            Metadata[] results = new Metadata[0];
            string crudTableName = null;

            tableType = db.GetTableType(viewName);
            if (tableType != null)
            {
                results = db.GetMetadata(viewName);
                crudTableName = tableType.Name;
            }
            else
                results = new Metadata[0];

            return new MetadataInfo()
            {
                viewName = viewName,
                metaData = results,
                crudTableName = crudTableName,
                queryBuilderOptions = jQueryBuilderModel.GenerateFilterOptions(tableType, results)
            };
        }

    }



    /// <summary>
    /// 
    /// </summary>
    /// <typeparam name="TDbContext">DynDbContext</typeparam>
    /// <typeparam name="TTemplate">BaseQueryTemplateSettings</typeparam>
    [ApiController]
    [Authorize]
    //[EnableCors("DynData")]
    [Route("/dyndata/[controller]")]
    public class DynDataController<TDbContext, TTemplate> : ControllerBase, IActionFilter
        where TDbContext : DynDbContext, new()
        where TTemplate : QueryTemplate<TDbContext>
    {
        private readonly ILogger<DynDataController<TDbContext>> logger;
        private readonly TDbContext db;
        private readonly TTemplate qryTpl;
        private readonly IServiceProvider provider;
        public DynDataController(ILogger<DynDataController<TDbContext>> logger, TDbContext db, TTemplate qryTpl, IServiceProvider provider)
        {
            this.logger = logger;
            this.db = db;
            this.qryTpl = qryTpl;
            this.provider = provider;
        }

        // Cancels reads and exports when the caller disconnects. Deliberately not passed to
        // SaveChangesAsync: a write that has started completes even when the caller goes away,
        // as it always did.
        private CancellationToken RequestAborted => HttpContext?.RequestAborted ?? CancellationToken.None;

        private bool HasView(string viewName)
        {
            return !string.IsNullOrEmpty(viewName) && (qryTpl.HasQueryName(viewName) || db.GetTableType(viewName) != null);
        }

        // Unknown view names are answered with 404 before the action runs.
        void IActionFilter.OnActionExecuting(ActionExecutingContext context)
        {
            if (context.RouteData.Values.TryGetValue("viewName", out var viewName) && !HasView(viewName as string))
                context.Result = NotFound();
        }
        void IActionFilter.OnActionExecuted(ActionExecutedContext context)
        {
        }

        [Route("viewNames")]
        [HttpPost]
        [HttpGet]
        public virtual string[] GetAllViewNames()
        {
            var tableNames = db.GetAllTableViewNames();
            var tplNames = qryTpl.GetQueryTemplateNames();
            return tableNames.Union(tplNames).OrderBy(t => t).ToArray();
        }

        [Route("{viewName}/datatable")]
        [HttpPost]
        public virtual async Task<DataTableJSResponse> GetDataTable(string viewName, [FromForm] DataTableJSRequest req)
        {
            IQueryable<dynamic> qry = null;
            Type valueType = null;
            Metadata[] metaArr = null;
            if (qryTpl.HasQueryName(viewName))
            {
                qry = (qryTpl.GetQuery(db, provider, viewName) as IQueryable<dynamic>).AsNoTrackingDynamic();
                valueType = qryTpl.GetValueType(db, provider, viewName);
                metaArr = qryTpl.GetMetadata(db, provider, viewName);
            }
            else
            {
                valueType = db.GetTableType(viewName);
                if (valueType != null)
                {
                    metaArr = db.GetMetadata(viewName);
                    qry = (db.GetQueryable(valueType) as IQueryable<dynamic>).AsNoTrackingDynamic();
                }
            }
            if (qry != null)
            {
                DynDataRequestGuard.ClampLength(provider, req);
                var page = await req.ToPagingResultAsync(qry, valueType, metaArr);
                var resp = new DataTableJSResponse(req, page);
                return resp;
            }
            else
                return new DataTableJSResponse(req, new PagingResult<dynamic>());
        }



        [Route("{viewName}/datatable/export")]
        [HttpPost]
        public virtual async Task<IActionResult> ExportDataTable(string viewName, [FromForm] DataTableJSExportRequest req)
        {
            string format = string.Empty;
            if (string.IsNullOrEmpty(req.format))
                format = "csv";
            else
                format = req.format;
            IQueryable<dynamic> qry = null;
            Type valueType = null;
            Metadata[] metadataArr = null;

            if (qryTpl.HasQueryName(viewName))
            {
                qry = (qryTpl.GetQuery(db, provider, viewName) as IQueryable<dynamic>).AsNoTrackingDynamic();
                valueType = qryTpl.GetValueType(db, provider, viewName);
                metadataArr = qryTpl.GetMetadata(db, provider, viewName);
            }
            else
            {
                valueType = db.GetTableType(viewName);
                if (valueType != null)
                {
                    qry = (db.GetQueryable(valueType) as IQueryable<dynamic>).AsNoTrackingDynamic();
                    metadataArr = db.GetMetadata(viewName);
                }
            }
            if (qry != null)
            {
                qry = req.ToQueryable(qry, valueType, metadataArr);
                format = format.ToLower();
                DynDataExportResult file;
                if (db.Handler != null)
                    file = await db.Handler.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                else
                    file = await DefaultExport.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                if (file != null && file.Buffer != null)
                    return File(file.Buffer, file.MimeType, file.FileName);
                else
                    return NotFound();
            }
            return NotFound();

        }

        [Route("{viewName}/list")]
        [HttpPost]
        public virtual async Task<PagingResult<dynamic>> GetList(string viewName, PagingRequest req)
        {
            IQueryable<dynamic> qry = null;
            if (qryTpl.HasQueryName(viewName))
                qry = qryTpl.GetQuery(db, provider, viewName, req.rules);
            else
                qry = db.Query(viewName, req.rules);
            if (qry != null)
            {
                if (!string.IsNullOrEmpty(req.orderBy))
                {
                    var asc = req.ascending.HasValue ? req.ascending.Value : true;
                    qry = qry.OrderBy(req.orderBy, asc);
                }
                return await qry.ToPagingResultAsync(DynDataRequestGuard.ClampPageSize(provider, req.pageSize), req.pageIndex);
            }
            else
                return new PagingResult<dynamic>();
        }


        [Route("{viewName}/export")]
        [HttpPost]
        public virtual async Task<IActionResult> Export(string viewName, ExportRequest req)
        {
            string format = string.Empty;
            if (string.IsNullOrEmpty(req.format))
                format = "csv";
            else
                format = req.format;
            IQueryable<dynamic> qry = null;
            Type valueType = null;
            Metadata[] metadataArr = null;

            if (qryTpl.HasQueryName(viewName))
            {
                qry = (qryTpl.GetQuery(db, provider, viewName, req.rules) as IQueryable<dynamic>).AsNoTrackingDynamic();
                valueType = qryTpl.GetValueType(db, provider, viewName);
                metadataArr = qryTpl.GetMetadata(db, provider, viewName);
            }
            else
            {
                valueType = db.GetTableType(viewName);
                if (valueType != null)
                {
                    qry = (db.Query(viewName, req.rules) as IQueryable<dynamic>).AsNoTrackingDynamic();
                    metadataArr = db.GetMetadata(viewName);
                }
            }
            if (qry != null)
            {
                if (!string.IsNullOrEmpty(req.orderBy))
                {
                    var asc = req.ascending.HasValue ? req.ascending.Value : true;
                    qry = qry.OrderBy(req.orderBy, asc);
                }
                format = format.ToLower();
                DynDataExportResult file;
                if (db.Handler != null)
                    file = await db.Handler.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                else
                    file = await DefaultExport.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                if (file != null && file.Buffer != null)
                    return File(file.Buffer, file.MimeType, file.FileName);
                else
                    return NotFound();
            }
            return NotFound();
        }
        [Route("{viewName}/dropdown")]
        [HttpGet]
        public virtual async Task<PagingResult<dynamic>> GetDropDown(string viewName, string keyField, string labelField, string search, int pageIndex, int pageSize)
        {
            IQueryable<dynamic> qry = null;
            Type valueType = null;
            ExpressionRule rule = null;
            if (!string.IsNullOrEmpty(search))
            {
                rule = new ExpressionRule()
                {
                    IsBracket = false,
                    ReferenceFieldName = labelField,
                    Operator = ExpressionOperator.Contains,
                    CompareFieldValue = search
                };
            }
            if (qryTpl.HasQueryName(viewName))
            {
                valueType = qryTpl.GetValueType(db, provider, viewName);
                qry = qryTpl.GetQuery(db, provider, viewName, rule);
            }
            else
            {
                valueType = db.GetTableType(viewName);
                qry = db.Query(viewName, rule);
            }
            if (qry != null)
            {
                //return qry.Select(valueType, keyField, labelField).ToPagingResult(pageSize, pageIndex);
                return await qry.ToPagingResultAsync(DynDataRequestGuard.ClampPageSize(provider, pageSize), pageIndex);
            }
            else
                return new PagingResult<dynamic>();
        }


        [Route("{viewName}/read")]
        [HttpPost]
        public virtual async Task<object> ReadRecord(string viewName, JToken data)
        {
            if (data == null)
                return NotFound();
            if (data.Type == JTokenType.Array)
                return NotFound();
            var jObj = data as JObject;
            if (jObj == null)
                return NotFound();
            if (jObj.Properties().Count() == 0)
                return NotFound();
            if (qryTpl.HasQueryName(viewName))
            {
                return await qryTpl.FindByKeyAsync(db, provider, viewName, jObj, RequestAborted);
            }
            else
            {
                return await db.FindByKeyAsync(viewName, jObj, RequestAborted);
            }
        }

        [Route("{viewName}/create")]
        [HttpPost]
        public virtual async Task<object[]> CreateRecord(string viewName, JToken value)
        {
            try
            {
                var dataArr = db.Create(viewName, value);
                await db.SaveChangesAsync();
                return dataArr;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error creating record in {ViewName}", viewName);
                throw;
            }
        }

        [Route("{viewName}/update")]
        [HttpPost]
        public virtual async Task<object[]> UpdateRecord(string viewName, JToken value)
        {
            try
            {
                var results = await db.UpdateAsync(viewName, value);
                await db.SaveChangesAsync();
                return results;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error updating record in {ViewName}", viewName);
                throw;
            }
        }

        [Route("{viewName}/delete")]
        [HttpPost]
        public virtual async Task<object[]> DeleteRecord(string viewName, JToken value)
        {
            try
            {
                var results = await db.DeleteAsync(viewName, value);
                await db.SaveChangesAsync();
                return results;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error deleting record in {ViewName}", viewName);
                throw;
            }
        }

        [Route("{viewName}/metadata")]
        [HttpPost]
        [HttpGet]
        public virtual MetadataInfo GetMetadata(string viewName)
        {
            Metadata[] results = new Metadata[0];
            string crudTableName = null;
            if (qryTpl.HasQueryName(viewName))
            {
                results = qryTpl.GetMetadata(db, provider, viewName);
                var crudTableType = qryTpl.GetCRUDTableType(viewName);
                if (crudTableType != null)
                    crudTableName = crudTableType.Name;
            }
            else
            {
                var tableType = db.GetTableType(viewName);
                if (tableType != null)
                {
                    results = db.GetMetadata(viewName);
                    crudTableName = tableType.Name;
                }
                else
                    results = new Metadata[0];
            }

            return new MetadataInfo()
            {
                viewName = viewName,
                metaData = results,
                crudTableName = crudTableName
            };
        }

        [Route("{viewName}/metadataQB")]
        [HttpPost]
        [HttpGet]
        public virtual MetadataInfo GetMetadataQB(string viewName)
        {
            Type tableType = null;
            Metadata[] results = new Metadata[0];
            string crudTableName = null;
            if (qryTpl.HasQueryName(viewName))
            {
                results = qryTpl.GetMetadata(db, provider, viewName);
                tableType = qryTpl.GetValueType(db, provider, viewName);
                var crudTableType = qryTpl.GetCRUDTableType(viewName);
                if (crudTableType != null)
                    crudTableName = crudTableType.Name;
            }
            else
            {
                tableType = db.GetTableType(viewName);
                if (tableType != null)
                {
                    results = db.GetMetadata(viewName);
                    crudTableName = tableType.Name;
                }
                else
                    results = new Metadata[0];
            }

            return new MetadataInfo()
            {
                viewName = viewName,
                metaData = results,
                crudTableName = crudTableName,
                queryBuilderOptions = jQueryBuilderModel.GenerateFilterOptions(tableType, results)
            };
        }
    }


    /// <summary>
    /// 
    /// </summary>
    /// <typeparam name="TDbContext">DynDbContext</typeparam>
    /// <typeparam name="TTemplate">BaseQueryTemplateSettings</typeparam>
    [ApiController]
    [Authorize]
    //[EnableCors("DynData")]
    [Route("/dyndata/[controller]")]
    public class DynDataController<TDbContext, TTemplate, TApiAuth> : ControllerBase
        where TDbContext : DynDbContext, new()
        where TTemplate : QueryTemplate<TDbContext>
        where TApiAuth : IDynDataAPIAuth
    {
        private readonly ILogger<DynDataController<TDbContext>> logger;
        private readonly TDbContext db;
        private readonly TTemplate qryTpl;
        private readonly IServiceProvider provider;
        private readonly IDynDataAPIAuth auth;

        public DynDataController(IServiceProvider provider, ILogger<DynDataController<TDbContext>> logger, TDbContext db, TTemplate qryTpl, TApiAuth auth)
        {
            this.logger = logger;
            this.db = db;
            this.qryTpl = qryTpl;
            this.provider = provider;
            this.auth = auth;
        }

        private bool IsAllowed(DynDataAPIMethod methodName, string viewName)
        {
            var controllerName = this.ControllerContext.ActionDescriptor.ControllerName;
            if (auth != null && !auth.IsAllowed(this.HttpContext, controllerName, db, methodName, viewName))
            {
                return false;
            }
            return true;
        }

        // Cancels reads and exports when the caller disconnects. Deliberately not passed to
        // SaveChangesAsync: a write that has started completes even when the caller goes away,
        // as it always did.
        private CancellationToken RequestAborted => HttpContext?.RequestAborted ?? CancellationToken.None;

        private bool HasView(string viewName)
        {
            return !string.IsNullOrEmpty(viewName) && (qryTpl.HasQueryName(viewName) || db.GetTableType(viewName) != null);
        }
        private IActionResult Forbidden()
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        [Route("viewNames")]
        [HttpPost]
        [HttpGet]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string[]))]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        public virtual IActionResult GetAllViewNames()
        {
            if (!IsAllowed(DynDataAPIMethod.ViewNames, null))
                return Forbidden();

            var tableNames = db.GetAllTableViewNames();
            var tplNames = qryTpl.GetQueryTemplateNames();
            return Ok(tableNames.Union(tplNames).OrderBy(t => t).ToArray());
        }

        [Route("{viewName}/datatable")]
        [HttpPost]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(DataTableJSResponse))]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public virtual async Task<IActionResult> GetDataTable(string viewName, [FromForm] DataTableJSRequest req)
        {
            if (!IsAllowed(DynDataAPIMethod.DataTable, viewName))
                return Forbidden();
            if (!HasView(viewName))
                return NotFound();
            IQueryable<dynamic> qry = null;
            Type valueType = null;
            Metadata[] metaArr = null;
            if (qryTpl.HasQueryName(viewName))
            {
                qry = (qryTpl.GetQuery(db, provider, viewName) as IQueryable<dynamic>).AsNoTrackingDynamic();
                valueType = qryTpl.GetValueType(db, provider, viewName);
                metaArr = qryTpl.GetMetadata(db, provider, viewName);
            }
            else
            {
                valueType = db.GetTableType(viewName);
                if (valueType != null)
                {
                    metaArr = db.GetMetadata(viewName);
                    qry = (db.GetQueryable(valueType) as IQueryable<dynamic>).AsNoTrackingDynamic();
                }
            }
            if (qry != null)
            {
                auth.ApplyRequest(this.HttpContext, db, viewName, req);
                DynDataRequestGuard.ClampLength(provider, req);
                var page = await req.ToPagingResultAsync(qry, valueType, metaArr);
                var resp = new DataTableJSResponse(req, page);
                return Ok(resp);
            }
            else
                return Ok(new DataTableJSResponse(req, new PagingResult<dynamic>()));
        }



        [Route("{viewName}/datatable/export")]
        [HttpPost]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FileContentResult))]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        public virtual async Task<IActionResult> ExportDataTable(string viewName, [FromForm] DataTableJSExportRequest req)
        {
            if (!IsAllowed(DynDataAPIMethod.DataTableExport, viewName))
                return Forbidden();
            if (!HasView(viewName))
                return NotFound();
            string format = string.Empty;
            if (string.IsNullOrEmpty(req.format))
                format = "csv";
            else
                format = req.format;
            IQueryable<dynamic> qry = null;
            Type valueType = null;
            Metadata[] metadataArr = null;

            if (qryTpl.HasQueryName(viewName))
            {
                qry = (qryTpl.GetQuery(db, provider, viewName) as IQueryable<dynamic>).AsNoTrackingDynamic();
                valueType = qryTpl.GetValueType(db, provider, viewName);
                metadataArr = qryTpl.GetMetadata(db, provider, viewName);
            }
            else
            {
                valueType = db.GetTableType(viewName);
                if (valueType != null)
                {
                    qry = (db.GetQueryable(valueType) as IQueryable<dynamic>).AsNoTrackingDynamic();
                    metadataArr = db.GetMetadata(viewName);
                }
            }
            if (qry != null)
            {
                auth.ApplyRequest(this.HttpContext, db, viewName, req);
                qry = req.ToQueryable(qry, valueType, metadataArr);
                format = format.ToLower();
                DynDataExportResult file;
                if (db.Handler != null)
                    file = await db.Handler.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                else
                    file = await DefaultExport.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                if (file != null && file.Buffer != null)
                    return File(file.Buffer, file.MimeType, file.FileName);
                else
                    return NotFound();
            }
            return NotFound();

        }

        [Route("{viewName}/list")]
        [HttpPost]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagingResult<dynamic>))]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public virtual async Task<IActionResult> GetList(string viewName, PagingRequest req)
        {
            if (!IsAllowed(DynDataAPIMethod.List, viewName))
                return Forbidden();
            if (!HasView(viewName))
                return NotFound();
            IQueryable<dynamic> qry = null;
            if (qryTpl.HasQueryName(viewName))
                qry = qryTpl.GetQuery(db, provider, viewName, req.rules);
            else
                qry = db.Query(viewName, req.rules);
            if (qry != null)
            {
                if (!string.IsNullOrEmpty(req.orderBy))
                {
                    var asc = req.ascending.HasValue ? req.ascending.Value : true;
                    qry = qry.OrderBy(req.orderBy, asc);
                }
                return Ok(await qry.ToPagingResultAsync(DynDataRequestGuard.ClampPageSize(provider, req.pageSize), req.pageIndex));
            }
            else
                return Ok(new PagingResult<dynamic>());
        }


        [Route("{viewName}/export")]
        [HttpPost]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FileContentResult))]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        public virtual async Task<IActionResult> Export(string viewName, ExportRequest req)
        {
            if (!IsAllowed(DynDataAPIMethod.Export, viewName))
                return Forbidden();
            if (!HasView(viewName))
                return NotFound();
            string format = string.Empty;
            if (string.IsNullOrEmpty(req.format))
                format = "csv";
            else
                format = req.format;
            IQueryable<dynamic> qry = null;
            Type valueType = null;
            Metadata[] metadataArr = null;

            if (qryTpl.HasQueryName(viewName))
            {
                qry = (qryTpl.GetQuery(db, provider, viewName, req.rules) as IQueryable<dynamic>).AsNoTrackingDynamic();
                valueType = qryTpl.GetValueType(db, provider, viewName);
                metadataArr = qryTpl.GetMetadata(db, provider, viewName);
            }
            else
            {
                valueType = db.GetTableType(viewName);
                if (valueType != null)
                {
                    qry = (db.Query(viewName, req.rules) as IQueryable<dynamic>).AsNoTrackingDynamic();
                    metadataArr = db.GetMetadata(viewName);
                }
            }
            if (qry != null)
            {
                if (!string.IsNullOrEmpty(req.orderBy))
                {
                    var asc = req.ascending.HasValue ? req.ascending.Value : true;
                    qry = qry.OrderBy(req.orderBy, asc);
                }
                format = format.ToLower();
                DynDataExportResult file;
                if (db.Handler != null)
                    file = await db.Handler.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                else
                    file = await DefaultExport.OnExportAsync(format, viewName, valueType, metadataArr, qry, RequestAborted);
                if (file != null && file.Buffer != null)
                    return File(file.Buffer, file.MimeType, file.FileName);
                else
                    return NotFound();
            }
            return NotFound();
        }


        [Route("{viewName}/dropdown")]
        [HttpGet]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagingResult<dynamic>))]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public virtual async Task<IActionResult> GetDropDown(string viewName, string keyField, string labelField, string search, int pageIndex, int pageSize)
        {
            if (!IsAllowed(DynDataAPIMethod.DropDown, viewName))
                return Forbidden();
            if (!HasView(viewName))
                return NotFound();

            IQueryable<dynamic> qry = null;
            Type valueType = null;
            ExpressionRule rule = null;
            if (!string.IsNullOrEmpty(search))
            {
                rule = new ExpressionRule()
                {
                    IsBracket = false,
                    ReferenceFieldName = labelField,
                    Operator = ExpressionOperator.Contains,
                    CompareFieldValue = search
                };
            }
            if (qryTpl.HasQueryName(viewName))
            {
                valueType = qryTpl.GetValueType(db, provider, viewName);
                qry = qryTpl.GetQuery(db, provider, viewName, rule);
            }
            else
            {
                valueType = db.GetTableType(viewName);
                qry = db.Query(viewName, rule);
            }
            if (qry != null)
            {
                //return qry.Select(valueType, keyField, labelField).ToPagingResult(pageSize, pageIndex);
                return Ok(await qry.ToPagingResultAsync(DynDataRequestGuard.ClampPageSize(provider, pageSize), pageIndex));
            }
            else
                return Ok(new PagingResult<dynamic>());
        }


        [Route("{viewName}/read")]
        [HttpPost]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(object))]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public virtual async Task<IActionResult> ReadRecord(string viewName, JToken data)
        {
            if (!IsAllowed(DynDataAPIMethod.Read, viewName))
                return Forbidden();
            if (!HasView(viewName))
                return NotFound();

            if (data == null)
                return NotFound();
            if (data.Type == JTokenType.Array)
                return NotFound();
            JObject jObj = data as JObject;
            if (jObj == null)
                return NotFound();
            if (jObj.Properties().Count() == 0)
                return NotFound();
            if (qryTpl.HasQueryName(viewName))
            {
                var obj = await qryTpl.FindByKeyAsync(db, provider, viewName, jObj, RequestAborted);
                return Ok(obj);
            }
            else
            {
                var obj = await db.FindByKeyAsync(viewName, jObj, RequestAborted);
                return Ok(obj);
            }
        }

        [Route("{viewName}/create")]
        [HttpPost]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(object[]))]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public virtual async Task<IActionResult> CreateRecord(string viewName, JToken value)
        {
            if (!IsAllowed(DynDataAPIMethod.Create, viewName))
                return Forbidden();
            if (!HasView(viewName))
                return NotFound();

            try
            {
                var dataArr = db.Create(viewName, value);
                await db.SaveChangesAsync();
                return Ok(dataArr);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error creating record in {ViewName}", viewName);
                throw;
            }
        }

        [Route("{viewName}/update")]
        [HttpPost]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(object[]))]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        public virtual async Task<IActionResult> UpdateRecord(string viewName, JToken value)
        {
            if (!IsAllowed(DynDataAPIMethod.Update, viewName))
                return Forbidden();
            if (!HasView(viewName))
                return NotFound();

            try
            {
                var results = await db.UpdateAsync(viewName, value);
                await db.SaveChangesAsync();
                return Ok(results);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error updating record in {ViewName}", viewName);
                throw;
            }
        }

        [Route("{viewName}/delete")]
        [HttpPost]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(object[]))]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public virtual async Task<IActionResult> DeleteRecord(string viewName, JToken value)
        {
            if (!IsAllowed(DynDataAPIMethod.Delete, viewName))
                return Forbidden();
            if (!HasView(viewName))
                return NotFound();

            try
            {
                var results = await db.DeleteAsync(viewName, value);
                await db.SaveChangesAsync();
                return Ok(results);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error deleting record in {ViewName}", viewName);
                throw;
            }
        }

        [Route("{viewName}/metadata")]
        [HttpPost]
        [HttpGet]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(MetadataInfo))]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public virtual IActionResult GetMetadata(string viewName)
        {
            if (!IsAllowed(DynDataAPIMethod.Metadata, viewName))
                return Forbidden();
            if (!HasView(viewName))
                return NotFound();

            Metadata[] results = new Metadata[0];
            string crudTableName = null;
            if (qryTpl.HasQueryName(viewName))
            {
                results = qryTpl.GetMetadata(db, provider, viewName);
                var crudTableType = qryTpl.GetCRUDTableType(viewName);
                if (crudTableType != null)
                    crudTableName = crudTableType.Name;
            }
            else
            {
                var tableType = db.GetTableType(viewName);
                if (tableType != null)
                {
                    results = db.GetMetadata(viewName);
                    crudTableName = tableType.Name;
                }
                else
                    results = new Metadata[0];
            }

            return Ok(new MetadataInfo()
            {
                viewName = viewName,
                metaData = results,
                crudTableName = crudTableName
            });
        }

        [Route("{viewName}/metadataQB")]
        [HttpPost]
        [HttpGet]
        [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(MetadataInfo))]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public virtual IActionResult GetMetadataQB(string viewName)
        {
            if (!IsAllowed(DynDataAPIMethod.MetadataQB, viewName))
                return Forbidden();
            if (!HasView(viewName))
                return NotFound();

            Type tableType = null;
            Metadata[] results = new Metadata[0];
            string crudTableName = null;
            if (qryTpl.HasQueryName(viewName))
            {
                results = qryTpl.GetMetadata(db, provider, viewName);
                tableType = qryTpl.GetValueType(db, provider, viewName);
                var crudTableType = qryTpl.GetCRUDTableType(viewName);
                if (crudTableType != null)
                    crudTableName = crudTableType.Name;
            }
            else
            {
                tableType = db.GetTableType(viewName);
                if (tableType != null)
                {
                    results = db.GetMetadata(viewName);
                    crudTableName = tableType.Name;
                }
                else
                    results = new Metadata[0];
            }
            return Ok(new MetadataInfo()
            {
                viewName = viewName,
                metaData = results,
                crudTableName = crudTableName,
                queryBuilderOptions = jQueryBuilderModel.GenerateFilterOptions(tableType, results)
            });
        }
    }
}
