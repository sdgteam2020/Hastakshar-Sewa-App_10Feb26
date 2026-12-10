using SignService.HttpClients;
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace SignService
{
    public class ErrorLog
    {
        private static readonly object FileLock = new object();

        // Prevent recursive API error logging
        private static readonly AsyncLocal<bool> IsSendingLog = new AsyncLocal<bool>();

        private const string LogApiEndpoint =  "api/ClientLogs/SaveClientLogs";
        // Prevent logging the same exception multiple times
        private static readonly object ExceptionLock = new object();

        private static readonly ConditionalWeakTable<Exception, object>
            LoggedExceptions = new ConditionalWeakTable<Exception, object>();

        // Allow only one logging API request at a time
        private static readonly SemaphoreSlim ApiLock = new SemaphoreSlim(1, 1);

        // API retry cooldown
        private static DateTime NextApiAttempt = DateTime.MinValue;

        private static readonly TimeSpan ApiCooldown = TimeSpan.FromSeconds(60);

        public static void LogErrorToFile( Exception ex, string error = "", bool isLocalError = false)
        {
            // Prevent recursive logging
            if (IsSendingLog.Value)
                return;

            // Prevent duplicate exception logging
            if (IsDuplicateException(ex))
                return;

            string ip = GetSafeIpAddress();

            // Local logging only
            if (isLocalError || ex == null)
            {
                WriteLocalLog(ip, ex, error);
                return;
            }

            // Send error to API
            SendLogToApi(ip, ex, error);
        }

        // =====================================================
        // SEND ERROR LOG TO API
        // =====================================================

        public static void SendLogToApi(
            string ip,
            Exception ex,
            string extra)
        {
            if (IsSendingLog.Value)
                return;

            _ = Task.Run(() => SendLogToApiAsync(
                ip,
                ex,
                extra,
                CancellationToken.None));
        }

        public static async Task SendLogToApiAsync(
            string ip,
            Exception ex,
            string extra,
            CancellationToken ct)
        {
            if (IsSendingLog.Value)
                return;

            IsSendingLog.Value = true;

            try
            {
                ct.ThrowIfCancellationRequested();

                var payload = BuildPayload(ip, ex, extra);

                await new ApiClient().PostRequestAsync<string>(
                    LogApiEndpoint,
                    payload
                );
            }
            catch (Exception apiEx)
            {
                // IMPORTANT:
                // Write directly to TXT file.
                // Do not call LogErrorToFile() again.

                string failureDetails =
                    $"Original Error: {extra}" +
                    $"\nAPI Status: Failed" +
                    $"\nAPI Endpoint: {LogApiEndpoint}" +
                    $"\nAPI Exception: {apiEx}";

                WriteLocalLog(ip, ex, failureDetails);
            }
            finally
            {
                IsSendingLog.Value = false;
            }
        }

        // =====================================================
        // WRITE ERROR TO LOCAL TXT FILE ONLY
        // =====================================================

        private static void WriteLocalLog(
            string ip,
            Exception ex,
            string error = "")
        {
            try
            {
                string errorMessage =
                    "\n=========================================";

                errorMessage +=
                    $"\nDate Time: {DateTime.Now:dd-MM-yyyy HH:mm:ss}";

                errorMessage +=
                    $"\nApplication: HastaksharSewa";

                errorMessage +=
                    $"\nApplication Version: {GetAppVersion()}";

                errorMessage +=
                    $"\nIP Address: {ip}";

                errorMessage +=
                    $"\nOperating System: {Environment.OSVersion}";

                errorMessage +=
                    $"\n64-bit OS: {Environment.Is64BitOperatingSystem}";

                errorMessage +=
                    $"\nMachine Name: {Environment.MachineName}";

                errorMessage +=
                    $"\nSystem Directory: {Environment.SystemDirectory}";

                errorMessage +=
                    $"\nUser Name: {Environment.UserName}";

                if (ex != null)
                {
                    errorMessage +=
                        $"\nException: {ex.Message}";

                    errorMessage +=
                        $"\nStack Trace: {ex.StackTrace}";

                    errorMessage +=
                        $"\nException Details: {ex}";
                }

                if (!string.IsNullOrWhiteSpace(error))
                {
                    errorMessage +=
                        $"\nAdditional Details: {error}";
                }

                errorMessage +=
                    "\n=========================================\n";

                string path = Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData);

                string appFolder = Path.Combine(path, "DGIS");

                string filePath = Path.Combine(
                    appFolder,
                    "ErrorLog.txt");

                lock (FileLock)
                {
                    Directory.CreateDirectory(appFolder);

                    File.AppendAllText(
                        filePath,
                        errorMessage);
                }
            }
            catch (Exception fileEx)
            {
                // Never call the error logger from here.
                Console.WriteLine(
                    $"Failed to write local log: {fileEx.Message}");
            }
        }

        // =====================================================
        // BUILD API PAYLOAD
        // =====================================================

        private static object BuildPayload(
            string ip,
            Exception ex,
            string extra)
        {
            string errMsg = string.Empty;

            errMsg +=
                $"\nException: {ex?.Message ?? "No exception message"}";

            errMsg +=
                $"\nStack Trace: {ex?.StackTrace ?? "No stack trace"}";

            errMsg +=
                $"\nExtra: {extra}";

            errMsg +=
                $"\nOperating System: {Environment.OSVersion}";

            errMsg +=
                $"\n64-bit OS: {Environment.Is64BitOperatingSystem}";

            errMsg +=
                $"\nMachine Name: {Environment.MachineName}";

            errMsg +=
                $"\nSystem Directory: {Environment.SystemDirectory}";

            errMsg +=
                $"\nUser Name: {Environment.UserName}";

            return new
            {
                ipAddress = ip,
                machineName = Environment.MachineName,
                errorMessage = errMsg,
                appName = "HastaksharSewa",
                appVersion = GetAppVersion()
            };
        }

        // =====================================================
        // GET IP ADDRESS SAFELY
        // =====================================================

        private static string GetSafeIpAddress()
        {
            try
            {
                return Service1.GetClientIpAddressSafe()
                       ?? "Unknown";
            }
            catch
            {
                return "Unknown";
            }
        }

        // =====================================================
        // GET APPLICATION VERSION
        // =====================================================

        private static string GetAppVersion()
        {
            try
            {
                return Assembly.GetEntryAssembly()?
                           .GetName().Version?.ToString()
                       ?? typeof(ErrorLog).Assembly
                           .GetName().Version?.ToString()
                       ?? "Unknown";
            }
            catch
            {
                return "Unknown";
            }
        }

        private static bool IsDuplicateException(Exception ex)
        {
            if (ex == null)
                return false;

            Exception rootException = ex.GetBaseException();

            lock (ExceptionLock)
            {
                object value;

                if (LoggedExceptions.TryGetValue(
                    rootException, out value))
                {
                    return true;
                }

                LoggedExceptions.Add(rootException, new object());

                return false;
            }
        }
    }
}