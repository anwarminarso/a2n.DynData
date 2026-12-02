using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;


namespace a2n.DynData
{
    /// <summary>The file produced by an export. <see cref="Buffer"/> is null when the format is not supported.</summary>
    public class DynDataExportResult
    {
        public DynDataExportResult(byte[] buffer, string mimeType, string fileName)
        {
            Buffer = buffer;
            MimeType = mimeType;
            FileName = fileName;
        }

        public byte[] Buffer { get; }
        public string MimeType { get; }
        public string FileName { get; }
    }

    public static class DefaultExport
    {
        public const string XlsxMimeType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        public const string CsvMimeType = "text/csv";

        /// <summary>
        /// Same files as <see cref="OnExport"/>, but the rows are read asynchronously.
        /// </summary>
        public static async Task<DynDataExportResult> OnExportAsync(string format, string viewName,
            Type valueType, Metadata[] metadataArr,
            IQueryable<dynamic> qry, CancellationToken cancellationToken = default)
        {
            format = format.ToLower();
            switch (format)
            {
                case "xlsx":
                    {
                        using (var ms = new MemoryStream())
                        {
                            await qry.ExportToExcelAsync(valueType, metadataArr, ms, cancellationToken);
                            return new DynDataExportResult(ms.ToArray(), XlsxMimeType, $"{viewName.ToHumanReadable()}.xlsx");
                        }
                    }
                case "csv":
                    {
                        using (var ms = new MemoryStream())
                        {
                            using (var sr = new StreamWriter(ms))
                            {
                                await qry.ExportToCSVAsync(metadataArr, sr, cancellationToken);
                            }
                            return new DynDataExportResult(ms.ToArray(), CsvMimeType, $"{viewName.ToHumanReadable()}.csv");
                        }
                    }
                default:
                    return new DynDataExportResult(null, "", "");
            }
        }

        public static void OnExport(string format, string viewName, 
            Type valueType, Metadata[] metadataArr,
            IQueryable<dynamic> qry,
            out byte[] buffer, out string mimeType, out string fileName)
        {
            format = format.ToLower();
            switch (format)
            {
                case "xlsx":
                    {
                        using (var ms = new MemoryStream())
                        {
                            qry.ExportToExcel(valueType, metadataArr, ms);
                            buffer = ms.ToArray();
                        }
                        mimeType = XlsxMimeType;
                        fileName = $"{viewName.ToHumanReadable()}.xlsx";
                    }
                    break;
                case "csv":
                    {
                        using (var ms = new MemoryStream())
                        {
                            using (var sr = new StreamWriter(ms))
                            {
                                qry.ExportToCSV(metadataArr, sr);
                            }
                            buffer = ms.ToArray();
                        }
                        mimeType = CsvMimeType;
                        fileName = $"{viewName.ToHumanReadable()}.csv";
                    }
                    break;
                default:
                    mimeType = "";
                    fileName = "";
                    buffer = null;
                    break;
            }
        }
    }
}
