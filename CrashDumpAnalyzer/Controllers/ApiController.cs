using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Microsoft.AspNetCore.WebUtilities;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using CrashDumpAnalyzer.Services;
using CrashDumpAnalyzer.Utilities;

namespace CrashDumpAnalyzer.Controllers
{
    [ApiController]
    [Route("Api/[Action]")]
    public class ApiController : Controller
    {
        private const long MaxFileSize = long.MaxValue;
        private readonly ILogger<ApiController> _logger;
        private readonly DumpFileService _files;
        private readonly CallstackService _callstacks;
        private readonly DumpAnalysisQueue _analysis;
        private readonly string _dumpPath;
        private readonly string[] _permittedExtensions;

        public ApiController(IConfiguration configuration, ILogger<ApiController> logger,
            DumpFileService files, CallstackService callstacks, DumpAnalysisQueue analysis)
        {
            _logger = logger;
            _files = files;
            _callstacks = callstacks;
            _analysis = analysis;
            _dumpPath = configuration.GetValue<string>("DumpPath") ?? string.Empty;
            var logExtensions = configuration.GetSection("LogFileAnalyzer").GetValue<string>("FileExtensions", ".txt;.log").Split(';');
            _permittedExtensions = [".dmp", ".dump", .. logExtensions];
        }

        [EndpointSummary("Dump and log file upload")]
        [EndpointDescription("Upload the dump and log files to analyze")]
        [Consumes("multipart/form-data")]
        [ProducesResponseType(StatusCodes.Status201Created)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [HttpPost]
        [DisableRequestSizeLimit]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxFileSize)]
        public async Task<IActionResult> UploadFiles()
        {
            if (Request.ContentType != null && !MultipartRequestHelper.IsMultipartContentType(Request.ContentType))
            {
                ModelState.AddModelError("File",
                    "The request couldn't be processed (Error 1).");
                // Log error

                return BadRequest(ModelState);
            }

            string boundary = MultipartRequestHelper.GetBoundary(
                MediaTypeHeaderValue.Parse(Request.ContentType));
            MultipartReader reader = new MultipartReader(boundary, HttpContext.Request.Body);
            MultipartSection? section = await reader.ReadNextSectionAsync();
            string uploadedFromIp = string.Empty;
            if (Request.HttpContext.Connection.RemoteIpAddress != null)
                uploadedFromIp = Request.HttpContext.Connection.RemoteIpAddress.ToString();

            string fileComment = string.Empty;
            if (section != null)
            {
                bool hasContentDispositionHeader =
                    ContentDispositionHeaderValue.TryParse(
                        section.ContentDisposition, out ContentDispositionHeaderValue? contentDisposition);
                if (hasContentDispositionHeader)
                {
                    if (contentDisposition != null && !MultipartRequestHelper
                            .HasFileContentDisposition(contentDisposition))
                    {
                        if (contentDisposition.Name == "fileComment")
                        {
                            using (var stringReader = new StreamReader(section.Body))
                            {
                                fileComment = await stringReader.ReadToEndAsync();
                            }
                            section = await reader.ReadNextSectionAsync();
                        }
                    }
                }
            }

            while (section != null)
            {
                bool hasContentDispositionHeader =
                    ContentDispositionHeaderValue.TryParse(
                        section.ContentDisposition, out ContentDispositionHeaderValue? contentDisposition);
                if (hasContentDispositionHeader)
                {
                    // This check assumes that there's a file
                    // present without form data. If form data
                    // is present, this method immediately fails
                    // and returns the model error.
                    if (contentDisposition != null && !MultipartRequestHelper
                            .HasFileContentDisposition(contentDisposition))
                    {
                        ModelState.AddModelError("File",
                            "The request couldn't be processed. If you provide a comment field, make sure it's first in the header order and the file byte arrays come after. (Error 2).");
                        // Log error

                        return BadRequest(ModelState);
                    }
                    // Don't trust the file name sent by the client. To display
                    // the file name, HTML-encode the value.

                    if (contentDisposition != null)
                    {
                        string? fileNameForDisplay = WebUtility.HtmlEncode(
                            contentDisposition.FileName.Value);
                        var ext = Path.GetExtension(contentDisposition.FileName.Value);
                        string fileNameForFileStorage = DateTime.Now.ToString("yyyyMMddHHmmss") + Path.GetRandomFileName() + ext;
                        long fileSize;
                        await using (FileStream targetStream = System.IO.File.Create(
                                         Path.Combine(_dumpPath, fileNameForFileStorage), 10_000_000))
                        {
                            var success = await FileHelpers.ProcessStreamedFile(
                                section, contentDisposition, ModelState,
                                _permittedExtensions, MaxFileSize, targetStream);

                            if (!ModelState.IsValid || !success)
                            {
                                targetStream.Close();
                                System.IO.File.Delete(Path.Combine(_dumpPath, fileNameForFileStorage));
                                return BadRequest(ModelState);
                            }
                            fileSize = targetStream.Length;

                            _logger.LogInformation(
                                "Uploaded file '{FileNameForDisplay}' saved to " +
                                "'{TargetFilePath}' as {FileNameForFileStorage}",
                                fileNameForDisplay, _dumpPath,
                                fileNameForFileStorage);
                        }
                        string? checksum = null;
                        if (string.Equals(ext, ".dmp", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(ext, ".dump", StringComparison.OrdinalIgnoreCase))
                        {
                            await using var fileStream = System.IO.File.OpenRead(Path.Combine(_dumpPath, fileNameForFileStorage));
                            checksum = Convert.ToHexString(await SHA256.HashDataAsync(fileStream));
                        }

                        var registered = await _files.RegisterUpload(fileNameForFileStorage, fileSize, uploadedFromIp,
                            fileComment, User.FindFirstValue(ClaimTypes.Name) ?? string.Empty,
                            User.FindFirstValue(ClaimTypes.Email) ?? string.Empty, checksum);
                        if (registered)
                        {
                            await _analysis.QueueUpload(fileNameForFileStorage, uploadedFromIp);
                        }
                        else
                        {
                            System.IO.File.Delete(Path.Combine(_dumpPath, fileNameForFileStorage));
                            _logger.LogInformation("Recorded duplicate dump upload '{FileNameForDisplay}' without keeping another copy", fileNameForDisplay);
                        }
                    }
                }
                // Drain any remaining section body that hasn't been consumed and
                // read the headers for the next section.
                section = await reader.ReadNextSectionAsync();
            }

            return Created(nameof(ApiController), null);
        }

        [EndpointSummary("Delete the callstack with the specified id")]
        [HttpPost]
        public async Task<IActionResult> DeleteDumpCallstack(int id, bool reallyDelete)
        {
            return await _callstacks.DeleteDumpCallstack(id, string.Empty, reallyDelete) ? NoContent() : NotFound();
        }

        [EndpointSummary("Count entries with version lower than specified that don't have tickets assigned")]
        [HttpGet]
        public async Task<IActionResult> CountOldEntries(string version)
        {
            if (string.IsNullOrWhiteSpace(version))
                return BadRequest("Version is required");
            try
            {
                var count = await _callstacks.CountOldEntries(version);
                return Ok(new { count });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error counting old entries");
                return StatusCode(500, "Error counting old entries");
            }
        }

        [EndpointSummary("Delete entries with version lower than specified that don't have tickets assigned")]
        [HttpPost]
        public async Task<IActionResult> DeleteOldEntries(string version, int batchSize = 10)
        {
            if (string.IsNullOrWhiteSpace(version))
                return BadRequest("Version is required");
            try
            {
                var deletedIds = await _callstacks.DeleteOldEntries(version, batchSize);
                return Ok(new { deletedCount = deletedIds.Count, deletedIds });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting old entries");
                return StatusCode(500, "Error deleting old entries");
            }
        }

        [EndpointSummary("Unlink the callstack with the specified id")]
        [HttpPost]
        public async Task<IActionResult> UnlinkDumpCallstack(int id)
        {
            return await _callstacks.UnlinkDumpCallstack(id) ? NoContent() : NotFound();
        }

        [EndpointSummary("Deletes the dump or log file for the specified dumpId")]
        [HttpPost]
        public async Task<IActionResult> DeleteDumpFile(int dumpId)
        {
            return await _callstacks.DeleteDumpFile(dumpId) ? NoContent() : NotFound();
        }

        [EndpointSummary("Download the dump/log file with the specified id")]
        [HttpGet("{id}")]
        public async Task<IActionResult> DownloadFile(int id)
        {
            var download = await _files.OpenDownload(id);
            if (download == null)
                return NotFound();
            return File(download.Content, download.ContentType, download.FileName);
        }

        [EndpointSummary("Set the fixed version or won't-fix status of the callstack with 'id'")]
        [HttpPost]
        public async Task<IActionResult> SetFixedVersion(int id, string? version, string? buildType, bool? wontFix = null)
        {
            var updated = await _callstacks.SetFixedVersion(id, version, buildType, wontFix);
            return updated || !wontFix.HasValue ? NoContent() : NotFound();
        }

        [EndpointSummary("Set or clear the won't-fix status of the callstack with 'id'")]
        [HttpPost]
        public async Task<IActionResult> SetWontFix(int id, bool? wontFix)
        {
            if (!wontFix.HasValue)
                return BadRequest("The won't-fix status is required");
            return await _callstacks.SetWontFix(id, wontFix.Value) ? NoContent() : NotFound();
        }

        [EndpointSummary("Set the 'version' and build type for the application with 'id'")]
        [HttpPost]
        public async Task<IActionResult> SetApplicationVersion(int id, string? version, string? buildType)
        {
            return await _callstacks.SetApplicationVersion(id, version, buildType) ? NoContent() : BadRequest();
        }

        [EndpointSummary("Set the ticket assigned to the callstack with id")]
        [HttpPost]
        public async Task<IActionResult> SetTicket(int id, string? ticket)
        {
            await _callstacks.SetTicket(id, ticket);
            return NoContent();
        }

        [EndpointSummary("Set the comment for the callstack with id")]
        [HttpPost]
        public async Task<IActionResult> SetComment(int id, string? comment)
        {
            await _callstacks.SetComment(id, comment);
            return NoContent();
        }

        [EndpointSummary("Link the callstack with 'id' to the callstack with 'toId'")]
        [HttpPost]
        public async Task<IActionResult> LinkCallstack(int id, int toId)
        {
            return await _callstacks.LinkCallstack(id, toId) ? NoContent() : BadRequest();
        }

        [EndpointSummary("Analyze all dump and log files of callstack 'callstackId' again")]
        [HttpPost]
        public async Task<IActionResult> ReAnalyzeDumpFile(int callstackId)
        {
            var callstacks = await _files.FindDumpsToReanalyze(callstackId);
            if (!callstacks.Any(cs => cs.DumpCallstackId == callstackId))
                return NotFound();

            var queuedIds = new HashSet<int>();
            foreach (var callstack in callstacks)
            {
                var files = callstack.DumpInfos.Concat(callstack.LogFileDatas
                    .Where(log => log.DumpFileInfo != null).Select(log => log.DumpFileInfo!));
                foreach (var file in files.Where(file => !string.IsNullOrEmpty(file.FilePath)))
                {
                    if (queuedIds.Add(file.DumpFileInfoId))
                        await _analysis.QueueReanalysis(file.FilePath, file.DumpFileInfoId,
                            callstack.ApplicationName == Constants.UnassignedDumpNames ? null : file.DumpCallstackId);
                }
            }
            return NoContent();
        }
    }
}
