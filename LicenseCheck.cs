using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Logging;

namespace HooligansBot
{
    internal static class LicenseCheck
    {
        private static readonly string ServerUrl = "https://webiste-hooligans-production.up.railway.app";
        private static readonly string PublicXmlKey = "<RSAKeyValue><Modulus>mqlG+GYzMagNSi11gR73WPNR5EcTQ/lPhSavRhjF5laV7wSmdrVQHBUWvHRCkHX3MghLsGCoEZivj/eK+sxP9AN9abl4e+Zt/9WLjrJEJ43ecsWzTROiTJ+PByx4kaOIoE0qFjLG0gs4yvHbxdOzzs7IiCUXRkCVA1bT2KvsmoMhBBgE6wwWrRn1TxstniCdwIaDkHRhQc5l9JBQzvaLNzqIf22JSef9PAKMS5/372lWSPBQ8xkexky+oyD2gN+1IvVdeXk/M0EyWQPdqRb+Ub9DHR6tT0YOI0x10FgHadA72RAApjuz9xDLolux6lLnlRK/K7s8YXeOKcCwG5AUiQ==</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
        private static readonly byte[] CacheEntropy =
            Encoding.UTF8.GetBytes("com.axion.hooligansbot.cache.v1");
        private static readonly TimeSpan OfflineGracePeriod = TimeSpan.FromHours(72);
        private static readonly TimeSpan PeriodicCheckInterval = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan MaximumClockSkew = TimeSpan.FromMinutes(5);
        private const string CacheMutexName = @"Local\HooligansBotLicenseCacheMutex";

        private static readonly object CacheLock = new object();
        private static readonly object PendingLogLock = new object();
        private static readonly Queue<PendingLog> PendingLogs = new Queue<PendingLog>();
        private static ManualLogSource log;
        private static int unityMainThreadId;
        private static Timer periodicTimer;
        private static CacheRecord lastValidResponse;
        private static string currentKey;
        private static string currentHwid;
        private static string currentVersion;
        private static int periodicCheckRunning;
        private static volatile bool isLicensed;

        private enum RequestResult
        {
            Valid,
            Unavailable,
            Rejected,
            MalformedRequest,
            Invalid
        }

        private sealed class CacheRecord
        {
            public string Key;
            public string Hwid;
            public string ExpiresAt;
            public string IssuedAt;
            public string Nonce;
            public string Token;
        }

        private enum PendingLogLevel
        {
            Info,
            Warning,
            Error
        }

        private sealed class PendingLog
        {
            public PendingLogLevel Level;
            public string Message;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int Length;
            public IntPtr Data;
        }

        private const int RegistryQueryValue = 0x0001;
        private const int RegistryWow64_64Key = 0x0100;
        private const int RegistryWow64_32Key = 0x0200;
        private const int RegistryString = 1;
        private const int RegistryExpandString = 2;
        private static readonly IntPtr HkeyLocalMachine = new IntPtr(unchecked((int)0x80000002));

        [DllImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", CharSet = CharSet.Unicode)]
        private static extern int RegOpenKeyEx(
            IntPtr key,
            string subKey,
            int options,
            int desiredAccess,
            out IntPtr result);

        [DllImport("advapi32.dll", EntryPoint = "RegQueryValueExW", CharSet = CharSet.Unicode)]
        private static extern int RegQueryValueEx(
            IntPtr key,
            string valueName,
            IntPtr reserved,
            out int type,
            [Out] byte[] data,
            ref int dataSize);

        [DllImport("advapi32.dll", EntryPoint = "RegCloseKey")]
        private static extern int RegCloseKey(IntPtr key);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptProtectData(
            ref DataBlob input,
            string description,
            ref DataBlob optionalEntropy,
            IntPtr reserved,
            IntPtr prompt,
            int flags,
            out DataBlob output);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(
            ref DataBlob input,
            out IntPtr description,
            ref DataBlob optionalEntropy,
            IntPtr reserved,
            IntPtr prompt,
            int flags,
            out DataBlob output);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr memory);

        internal static bool IsLicensed
        {
            get { return isLicensed; }
        }

        internal static void WriteBootDiagnostic(string pluginName, string message)
        {
            try
            {
                DirectoryInfo configDirectory = Directory.GetParent(Paths.ConfigPath);
                if (configDirectory == null)
                    return;

                string path = Path.Combine(configDirectory.FullName, "PluginBootDebug.log");
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff",
                    CultureInfo.InvariantCulture) + " [" + pluginName + "] " + message +
                    Environment.NewLine;
                File.AppendAllText(path, line, Encoding.UTF8);
            }
            catch (Exception)
            {
            }
        }

        internal static void PumpMainThreadLogs()
        {
            if (Thread.CurrentThread.ManagedThreadId != Interlocked.CompareExchange(ref unityMainThreadId, 0, 0))
                return;

            while (true)
            {
                PendingLog pending;
                Monitor.Enter(PendingLogLock);
                try
                {
                    if (PendingLogs.Count == 0) return;
                    pending = PendingLogs.Dequeue();
                }
                finally
                {
                    Monitor.Exit(PendingLogLock);
                }

                ManualLogSource logger = log;
                if (logger == null) continue;
                if (pending.Level == PendingLogLevel.Info)
                    logger.LogInfo(pending.Message);
                else if (pending.Level == PendingLogLevel.Warning)
                    logger.LogWarning(pending.Message);
                else
                    logger.LogError(pending.Message);
            }
        }

        private static void LogInfo(string message)
        {
            QueueOrWriteLog(PendingLogLevel.Info, message);
        }

        private static void LogWarning(string message)
        {
            QueueOrWriteLog(PendingLogLevel.Warning, message);
        }

        private static void LogError(string message)
        {
            QueueOrWriteLog(PendingLogLevel.Error, message);
        }

        private static void QueueOrWriteLog(PendingLogLevel level, string message)
        {
            if (log == null) return;
            if (Thread.CurrentThread.ManagedThreadId == Interlocked.CompareExchange(ref unityMainThreadId, 0, 0))
            {
                if (level == PendingLogLevel.Info)
                    log.LogInfo(message);
                else if (level == PendingLogLevel.Warning)
                    log.LogWarning(message);
                else
                    log.LogError(message);
                return;
            }

            Monitor.Enter(PendingLogLock);
            try
            {
                PendingLogs.Enqueue(new PendingLog { Level = level, Message = message });
            }
            finally
            {
                Monitor.Exit(PendingLogLock);
            }
        }

        internal static bool VerifyOrExit(ManualLogSource logger, string version)
        {
            log = logger;
            Interlocked.Exchange(ref unityMainThreadId, Thread.CurrentThread.ManagedThreadId);
            currentVersion = version;
            isLicensed = false;

            try
            {
                string keyPath = Path.Combine(Paths.ConfigPath, "hooligansbot.key");
                if (!File.Exists(keyPath))
                {
                    return FailVerification(
                        "[License] License key file is missing. Reinstall or use the HooligansBot Activator.");
                }

                string keyContents = File.ReadAllText(keyPath, Encoding.UTF8);
                string key = keyContents.Trim();
                if (key.Contains("\r") || key.Contains("\n") || !IsValidKeyFormat(key))
                {
                    return FailVerification("[License] License key file has an invalid format.");
                }

                LogInfo("[License] Reading the machine activation identifier.");
                string hwid = GetMachineId();
                LogInfo("[License] Machine activation identifier read.");
                if (string.IsNullOrEmpty(hwid))
                {
                    return FailVerification(
                        "[License] This computer's activation identifier could not be read.");
                }

                currentKey = key;
                currentHwid = hwid;

                CacheRecord response;
                LogInfo("[License] Sending activation request.");
                RequestResult result = RequestLicense(
                    "/api/activate", key, hwid, version, out response);
                LogInfo("[License] Activation request completed with result " + result + ".");
                if (result == RequestResult.Valid)
                {
                    lastValidResponse = response;
                    isLicensed = true;
                    TryWriteCache(response);
                    StartMonitoring();
                    LogInfo("[License] Activation verified.");
                    return true;
                }

                if (result == RequestResult.Unavailable)
                {
                    CacheRecord cached;
                    if (TryGetCachedResponse(key, hwid, out cached))
                    {
                        lastValidResponse = cached;
                        isLicensed = true;
                        StartMonitoring();
                        LogWarning("[License] Server unavailable; using a verified offline activation for up to 72 hours.");
                        return true;
                    }

                    return FailVerification(
                        "[License] Server unavailable and no valid offline activation is available.");
                }

                if (result == RequestResult.Rejected)
                    return FailVerification(
                        "[License] Activation was rejected. Check the key, expiry, and computer binding.");
                else if (result == RequestResult.MalformedRequest)
                    return FailVerification(
                        "[License] The server could not parse the activation request. Update the plugin and try again.");
                return FailVerification("[License] The activation response could not be verified.");
            }
            catch (Exception exception)
            {
                return FailVerification(
                    "[License] Activation could not be completed: " + exception);
            }
        }

        private static bool FailVerification(string reason)
        {
            if (log != null)
                log.LogError(reason);
            return false;
        }

        internal static void StopMonitoring()
        {
            Timer timer = Interlocked.Exchange(ref periodicTimer, null);
            if (timer != null) timer.Dispose();
            isLicensed = false;
        }

        private static void StartMonitoring()
        {
            Timer timer = new Timer(
                CheckLicenseInBackground,
                null,
                PeriodicCheckInterval,
                PeriodicCheckInterval);
            Timer previous = Interlocked.Exchange(ref periodicTimer, timer);
            if (previous != null) previous.Dispose();
        }

        private static void CheckLicenseInBackground(object state)
        {
            if (Interlocked.Exchange(ref periodicCheckRunning, 1) != 0) return;

            try
            {
                CacheRecord response;
                RequestResult result = RequestLicense(
                    "/api/check",
                    currentKey,
                    currentHwid,
                    currentVersion,
                    out response);
                if (result == RequestResult.Valid)
                {
                    Monitor.Enter(CacheLock);
                    try
                    {
                        lastValidResponse = response;
                    }
                    finally
                    {
                        Monitor.Exit(CacheLock);
                    }
                    TryWriteCache(response);
                    return;
                }

                if (result == RequestResult.Unavailable)
                {
                    CacheRecord cached;
                    if (TryGetCachedResponse(currentKey, currentHwid, out cached))
                    {
                        Monitor.Enter(CacheLock);
                        try
                        {
                            lastValidResponse = cached;
                        }
                        finally
                        {
                            Monitor.Exit(CacheLock);
                        }
                        LogWarning("[License] Periodic check unavailable; the verified offline activation remains within its grace period.");
                        return;
                    }
                }

                isLicensed = false;
                if (result == RequestResult.Rejected)
                    LogWarning("[License] License is no longer accepted by the server; the bot will stop.");
                else if (result == RequestResult.MalformedRequest)
                    LogWarning("[License] The server could not parse the periodic license request; the bot will stop.");
                else
                    LogWarning("[License] License verification failed; the bot will stop.");
            }
            catch (Exception exception)
            {
                LogFailure(exception);
                CacheRecord cached;
                if (TryGetCachedResponse(currentKey, currentHwid, out cached))
                {
                    Monitor.Enter(CacheLock);
                    try
                    {
                        lastValidResponse = cached;
                    }
                    finally
                    {
                        Monitor.Exit(CacheLock);
                    }
                    return;
                }

                isLicensed = false;
                LogWarning("[License] License verification failed; the bot will stop.");
            }
            finally
            {
                Interlocked.Exchange(ref periodicCheckRunning, 0);
            }
        }

        private static RequestResult RequestLicense(
            string endpoint,
            string key,
            string hwid,
            string version,
            out CacheRecord response)
        {
            response = null;
            LogInfo("[License] Creating request nonce.");
            string nonce = CreateNonce();
            LogInfo("[License] Request nonce created.");
            byte[] requestBody = Encoding.UTF8.GetBytes(
                "{\"key\":" + JsonQuote(key) +
                ",\"hwid\":" + JsonQuote(hwid) +
                ",\"version\":" + JsonQuote(version) +
                ",\"nonce\":" + JsonQuote(nonce) + "}");

            int statusCode;
            string body;
            string failure;
            LogInfo("[License] Sending HTTPS request to the license server.");
            if (!SendRequest(endpoint, requestBody, out statusCode, out body, out failure))
            {
                LogWarning("[License] HTTPS request could not be completed: " +
                    SanitizeServerMessage(failure, key, hwid));
                return RequestResult.Unavailable;
            }

            LogInfo("[License] HTTPS response received with status " + statusCode + ".");
            if (statusCode != (int)HttpStatusCode.OK)
            {
                string rejectionReason = ExtractJsonField(body, "detail");
                if (string.IsNullOrEmpty(rejectionReason))
                    rejectionReason = ExtractJsonField(body, "msg");
                if (string.IsNullOrEmpty(rejectionReason))
                    rejectionReason = ExtractJsonField(body, "message");
                if (!string.IsNullOrEmpty(rejectionReason))
                {
                    rejectionReason = SanitizeServerMessage(rejectionReason, key, hwid);
                    LogWarning("[License] Server rejection detail: " + rejectionReason);
                }
                return ClassifyHttpFailure(statusCode);
            }
            string validationFailure;
            if (!TryReadResponse(body, key, hwid, nonce, out response, out validationFailure))
            {
                LogWarning("[License] Server response validation failed: " + validationFailure);
                return RequestResult.Invalid;
            }
            return RequestResult.Valid;
        }

        private static bool SendRequest(
            string endpoint,
            byte[] requestBody,
            out int statusCode,
            out string responseBody,
            out string failure)
        {
            statusCode = 0;
            responseBody = null;
            failure = null;

            if (endpoint != "/api/activate" && endpoint != "/api/check")
            {
                failure = "Unsupported license endpoint.";
                return false;
            }

            string url = ServerUrl + endpoint;
            string script = @"
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try {
    $requestBase64 = [Console]::In.ReadLine()
    $requestBody = [Convert]::FromBase64String($requestBase64)
    [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12
    $request = [System.Net.HttpWebRequest]([System.Net.WebRequest]::Create(__LICENSE_URL__))
    $request.Method = 'POST'
    $request.ContentType = 'application/json; charset=utf-8'
    $request.Accept = 'application/json'
    $request.Timeout = 8000
    $request.ReadWriteTimeout = 8000
    $request.ContentLength = $requestBody.Length

    $requestStream = $request.GetRequestStream()
    try {
        $requestStream.Write($requestBody, 0, $requestBody.Length)
    } finally {
        $requestStream.Close()
    }

    try {
        $response = $request.GetResponse()
    } catch [System.Net.WebException] {
        if ($_.Exception.Response -eq $null) { throw }
        $response = $_.Exception.Response
    }

    $status = [int]$response.StatusCode
    $responseBody = ''
    $responseStream = $response.GetResponseStream()
    if ($responseStream -ne $null) {
        $reader = New-Object System.IO.StreamReader($responseStream, [System.Text.Encoding]::UTF8)
        try {
            $responseBody = $reader.ReadToEnd()
        } finally {
            $reader.Close()
        }
    }
    $response.Close()
    $encodedBody = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($responseBody))
    [Console]::Out.WriteLine('__LICENSE_RESPONSE__|' + $status + '|' + $encodedBody)
} catch {
    $encodedFailure = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes([string]$_.Exception.Message))
    [Console]::Out.WriteLine('__LICENSE_FAILURE__|' + $encodedFailure)
    exit 0
}";
            script = script.Replace("__LICENSE_URL__", QuotePowerShellString(url));
            string encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoLogo -NoProfile -NonInteractive -EncodedCommand " + encodedScript,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            try
            {
                using (Process process = Process.Start(startInfo))
                {
                    if (process == null)
                    {
                        failure = "Windows PowerShell could not be started.";
                        return false;
                    }

                    byte[] encodedRequest = Encoding.ASCII.GetBytes(
                        Convert.ToBase64String(requestBody) + "\r\n");
                    process.StandardInput.BaseStream.Write(
                        encodedRequest, 0, encodedRequest.Length);
                    process.StandardInput.BaseStream.Flush();
                    process.StandardInput.Close();
                    if (!process.WaitForExit(15000))
                    {
                        process.Kill();
                        failure = "The license server request timed out.";
                        return false;
                    }

                    string output = process.StandardOutput.ReadToEnd();
                    string errorOutput = process.StandardError.ReadToEnd();
                    if (process.ExitCode != 0)
                    {
                        failure = "Windows PowerShell exited with code " + process.ExitCode +
                            (string.IsNullOrEmpty(errorOutput) ? "." : ": " + errorOutput.Trim());
                        return false;
                    }

                    return TryParsePowerShellResponse(
                        output, out statusCode, out responseBody, out failure);
                }
            }
            catch (Exception exception)
            {
                failure = exception.Message;
                return false;
            }
        }

        private static bool TryParsePowerShellResponse(
            string output,
            out int statusCode,
            out string responseBody,
            out string failure)
        {
            statusCode = 0;
            responseBody = null;
            failure = null;

            if (!string.IsNullOrEmpty(output))
            {
                string[] lines = output.Split(
                    new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string line in lines)
                {
                    string[] fields = line.Split('|');
                    if (fields.Length == 3 &&
                        string.Equals(fields[0], "__LICENSE_RESPONSE__", StringComparison.Ordinal))
                    {
                        if (!int.TryParse(
                            fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out statusCode))
                        {
                            failure = "Windows PowerShell returned an invalid HTTP status.";
                            return false;
                        }

                        try
                        {
                            responseBody = Encoding.UTF8.GetString(
                                Convert.FromBase64String(fields[2]));
                            return true;
                        }
                        catch (FormatException)
                        {
                            failure = "Windows PowerShell returned an invalid response body.";
                            return false;
                        }
                    }

                    if (fields.Length == 2 &&
                        string.Equals(fields[0], "__LICENSE_FAILURE__", StringComparison.Ordinal))
                    {
                        try
                        {
                            failure = Encoding.UTF8.GetString(Convert.FromBase64String(fields[1]));
                        }
                        catch (FormatException)
                        {
                            failure = "Windows PowerShell could not complete the HTTPS request.";
                        }
                        return false;
                    }
                }
            }

            failure = "Windows PowerShell returned no valid HTTPS response.";
            return false;
        }

        private static string QuotePowerShellString(string value)
        {
            return "'" + value.Replace("'", "''") + "'";
        }

        private static RequestResult ClassifyHttpFailure(int statusCode)
        {
            if (statusCode == 429 || statusCode >= 500)
                return RequestResult.Unavailable;
            if (statusCode == 422)
                return RequestResult.MalformedRequest;
            if (statusCode == 400 || statusCode == 401 || statusCode == 403)
                return RequestResult.Rejected;
            return RequestResult.Invalid;
        }

        private static string SanitizeServerMessage(string message, string key, string hwid)
        {
            string sanitized = message
                .Replace(key, "[redacted]")
                .Replace(hwid, "[redacted]")
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Trim();
            const int MaximumLogLength = 240;
            if (sanitized.Length > MaximumLogLength)
                sanitized = sanitized.Substring(0, MaximumLogLength);
            return sanitized;
        }

        private static void LogFailure(Exception exception)
        {
            LogError("[License] Failed: " + exception.Message + " | Inner: " +
                (exception.InnerException?.Message ?? "none"));
        }

        private static bool TryReadResponse(
            string json,
            string key,
            string hwid,
            string requestedNonce,
            out CacheRecord response,
            out string failure)
        {
            response = null;
            failure = null;
            if (!string.Equals(ExtractJsonLiteral(json, "ok"), "true", StringComparison.Ordinal))
            {
                failure = "The response is missing a successful status.";
                return false;
            }

            string expiresAt = ExtractJsonField(json, "expires_at");
            string issuedAt = ExtractJsonField(json, "issued_at");
            string nonce = ExtractJsonField(json, "nonce");
            string token = ExtractJsonField(json, "token");
            if (string.IsNullOrEmpty(expiresAt) ||
                string.IsNullOrEmpty(issuedAt) ||
                string.IsNullOrEmpty(nonce) ||
                string.IsNullOrEmpty(token))
            {
                failure = "The response is missing one or more required fields.";
                return false;
            }
            if (!string.Equals(nonce, requestedNonce, StringComparison.Ordinal))
            {
                failure = "The response nonce does not match the request.";
                return false;
            }
            if (!IsValidExpiration(expiresAt))
            {
                failure = "The response expiry is malformed or has passed.";
                return false;
            }
            if (!IsValidIssueTime(issuedAt, DateTime.UtcNow, false))
            {
                failure = "The response issue timestamp is invalid or outside the allowed clock skew.";
                return false;
            }
            if (!VerifyToken(key, hwid, expiresAt, issuedAt, nonce, token))
            {
                failure = "The response token is malformed or does not match the embedded public key.";
                return false;
            }

            response = new CacheRecord
            {
                Key = key,
                Hwid = hwid,
                ExpiresAt = expiresAt,
                IssuedAt = issuedAt,
                Nonce = nonce,
                Token = token
            };
            return true;
        }

        private static bool TryReadValidCache(string key, string hwid, out CacheRecord record)
        {
            record = null;
            try
            {
                using (Mutex cacheMutex = new Mutex(false, CacheMutexName))
                {
                    bool acquired = false;
                    try
                    {
                        try
                        {
                            cacheMutex.WaitOne();
                            acquired = true;
                        }
                        catch (AbandonedMutexException)
                        {
                            acquired = true;
                        }

                        string cachePath = Path.Combine(Paths.ConfigPath, "hooligansbot.cache");
                        return TryReadCacheFile(cachePath, key, hwid, out record);
                    }
                    finally
                    {
                        if (acquired) cacheMutex.ReleaseMutex();
                    }
                }
            }
            catch (Exception exception)
            {
                LogWarning("[License] Cache warning: " + exception);
                return TryReadCacheFileWithLock(key, hwid, out record);
            }
        }

        private static bool TryReadCacheFileWithLock(
            string key,
            string hwid,
            out CacheRecord record)
        {
            record = null;
            try
            {
                Monitor.Enter(CacheLock);
                try
                {
                    string cachePath = Path.Combine(Paths.ConfigPath, "hooligansbot.cache");
                    return TryReadCacheFile(cachePath, key, hwid, out record);
                }
                finally
                {
                    Monitor.Exit(CacheLock);
                }
            }
            catch (Exception exception)
            {
                LogWarning("[License] Cache warning: " + exception);
                return false;
            }
        }

        private static bool TryReadCacheFile(
            string cachePath,
            string key,
            string hwid,
            out CacheRecord record)
        {
            record = null;
            if (!File.Exists(cachePath)) return false;

            byte[] protectedData = File.ReadAllBytes(cachePath);
            byte[] clearData = TransformCacheData(protectedData, false);
            string[] fields = Encoding.UTF8.GetString(clearData).Split('\n');
            if (fields.Length != 6)
                return false;

            var candidate = new CacheRecord
            {
                Key = fields[0],
                Hwid = fields[1],
                ExpiresAt = fields[2],
                IssuedAt = fields[3],
                Nonce = fields[4],
                Token = fields[5]
            };

            if (!IsValidCacheRecord(candidate, key, hwid)) return false;

            record = candidate;
            return true;
        }

        private static bool TryGetCachedResponse(string key, string hwid, out CacheRecord record)
        {
            Monitor.Enter(CacheLock);
            try
            {
                if (IsValidCacheRecord(lastValidResponse, key, hwid))
                {
                    record = lastValidResponse;
                    return true;
                }
            }
            finally
            {
                Monitor.Exit(CacheLock);
            }
            return TryReadValidCache(key, hwid, out record);
        }

        private static bool IsValidCacheRecord(CacheRecord record, string key, string hwid)
        {
            return record != null &&
                string.Equals(record.Key, key, StringComparison.Ordinal) &&
                string.Equals(record.Hwid, hwid, StringComparison.Ordinal) &&
                IsValidExpiration(record.ExpiresAt) &&
                IsValidIssueTime(record.IssuedAt, DateTime.UtcNow, true) &&
                VerifyToken(
                    record.Key,
                    record.Hwid,
                    record.ExpiresAt,
                    record.IssuedAt,
                    record.Nonce,
                    record.Token);
        }

        private static void TryWriteCache(CacheRecord record)
        {
            string temporaryPath = null;
            string cachePath = null;
            byte[] protectedData = null;
            try
            {
                string serialized = string.Join("\n", new[]
                {
                    record.Key,
                    record.Hwid,
                    record.ExpiresAt,
                    record.IssuedAt,
                    record.Nonce,
                    record.Token
                });
                protectedData = TransformCacheData(Encoding.UTF8.GetBytes(serialized), true);
                string configPath = Paths.ConfigPath;
                cachePath = Path.Combine(configPath, "hooligansbot.cache");
                temporaryPath = cachePath + ".tmp";
                using (Mutex cacheMutex = new Mutex(false, CacheMutexName))
                {
                    bool acquired = false;
                    try
                    {
                        try
                        {
                            cacheMutex.WaitOne();
                            acquired = true;
                        }
                        catch (AbandonedMutexException)
                        {
                            acquired = true;
                        }

                        Directory.CreateDirectory(configPath);
                        File.WriteAllBytes(temporaryPath, protectedData);
                        if (File.Exists(cachePath))
                            File.Replace(temporaryPath, cachePath, null);
                        else
                            File.Move(temporaryPath, cachePath);
                    }
                    finally
                    {
                        if (acquired) cacheMutex.ReleaseMutex();
                    }
                }
            }
            catch (Exception exception)
            {
                LogWarning("[License] Cache warning: " + exception);
                try
                {
                    if (!string.IsNullOrEmpty(temporaryPath) && File.Exists(temporaryPath))
                        File.Delete(temporaryPath);
                }
                catch (Exception cleanupException)
                {
                    LogWarning("[License] Cache warning: " + cleanupException);
                }

                if (protectedData == null || string.IsNullOrEmpty(cachePath))
                    return;

                try
                {
                    Monitor.Enter(CacheLock);
                    try
                    {
                        Directory.CreateDirectory(Paths.ConfigPath);
                        File.WriteAllBytes(cachePath, protectedData);
                    }
                    finally
                    {
                        Monitor.Exit(CacheLock);
                    }
                }
                catch (Exception fallbackException)
                {
                    LogWarning("[License] Cache warning: " + fallbackException);
                }
            }
        }

        private static bool VerifyToken(
            string key,
            string hwid,
            string expiresAt,
            string issuedAt,
            string nonce,
            string token)
        {
            byte[] signature;
            try
            {
                signature = Convert.FromBase64String(token);
            }
            catch (FormatException)
            {
                LogVerifyDiagnostic("The token is not valid Base-64.");
                return false;
            }

            string payload = key + "|" + hwid + "|" + expiresAt + "|" + issuedAt + "|" + nonce;
            byte[] payloadBytes = Encoding.UTF8.GetBytes(payload);

            try
            {
                byte[] modulus = ReadPublicModulus();
                if (signature.Length != modulus.Length)
                {
                    LogVerifyDiagnostic("The signature length does not match the public key.");
                    return false;
                }

                byte[] hash;
                using (SHA256 sha = SHA256.Create())
                    hash = sha.ComputeHash(payloadBytes);

                byte[] recovered = ModPow65537(signature, modulus);
                return recovered != null && SequenceEquals(recovered, BuildExpectedEncoding(hash, modulus.Length));
            }
            catch (Exception exception)
            {
                LogVerifyDiagnostic("Verification failed: " +
                    exception.GetType().Name + ": " + exception.Message);
                return false;
            }
        }

        private static void LogVerifyDiagnostic(string message)
        {
            if (log != null)
                LogWarning("[License] Signature check: " + message);
        }

        // Unity's embedded Mono cannot verify RSA-SHA256, so PKCS#1 v1.5 is checked directly.
        private static byte[] ReadPublicModulus()
        {
            const string Open = "<Modulus>";
            const string Close = "</Modulus>";
            int start = PublicXmlKey.IndexOf(Open, StringComparison.Ordinal) + Open.Length;
            int end = PublicXmlKey.IndexOf(Close, StringComparison.Ordinal);
            return Convert.FromBase64String(PublicXmlKey.Substring(start, end - start));
        }

        private static byte[] BuildExpectedEncoding(byte[] hash, int length)
        {
            byte[] digestInfoPrefix =
            {
                0x30, 0x31, 0x30, 0x0d, 0x06, 0x09, 0x60, 0x86, 0x48, 0x01,
                0x65, 0x03, 0x04, 0x02, 0x01, 0x05, 0x00, 0x04, 0x20
            };
            var encoded = new byte[length];
            int tailLength = digestInfoPrefix.Length + hash.Length;
            encoded[1] = 0x01;
            for (int i = 2; i < length - tailLength - 1; i++)
                encoded[i] = 0xFF;
            Array.Copy(digestInfoPrefix, 0, encoded, length - tailLength, digestInfoPrefix.Length);
            Array.Copy(hash, 0, encoded, length - hash.Length, hash.Length);
            return encoded;
        }

        private static bool SequenceEquals(byte[] left, byte[] right)
        {
            if (left.Length != right.Length) return false;
            int difference = 0;
            for (int i = 0; i < left.Length; i++)
                difference |= left[i] ^ right[i];
            return difference == 0;
        }

        private static uint[] BigFromBytes(byte[] bigEndian, int words)
        {
            var value = new uint[words];
            for (int i = 0; i < bigEndian.Length; i++)
            {
                int bit = (bigEndian.Length - 1 - i) * 8;
                value[bit / 32] |= (uint)bigEndian[i] << (bit % 32);
            }
            return value;
        }

        private static int BigCompare(uint[] left, uint[] right)
        {
            for (int i = left.Length - 1; i >= 0; i--)
            {
                if (left[i] != right[i])
                    return left[i] > right[i] ? 1 : -1;
            }
            return 0;
        }

        private static void BigSubtract(uint[] value, uint[] amount)
        {
            long borrow = 0;
            for (int i = 0; i < value.Length; i++)
            {
                long difference = (long)value[i] - amount[i] - borrow;
                borrow = difference < 0 ? 1 : 0;
                value[i] = unchecked((uint)difference);
            }
        }

        private static uint[] BigMultiplyMod(uint[] left, uint[] right, uint[] modulus)
        {
            int words = modulus.Length;
            var product = new uint[words * 2];
            for (int i = 0; i < words; i++)
            {
                ulong carry = 0;
                for (int j = 0; j < words; j++)
                {
                    ulong current = (ulong)left[i] * right[j] + product[i + j] + carry;
                    product[i + j] = (uint)current;
                    carry = current >> 32;
                }
                product[i + words] = (uint)carry;
            }

            // Bitwise long division keeps the remainder below the modulus.
            var remainder = new uint[words + 1];
            var extendedModulus = new uint[words + 1];
            Array.Copy(modulus, extendedModulus, words);
            for (int bit = words * 64 - 1; bit >= 0; bit--)
            {
                uint carryBit = (product[bit / 32] >> (bit % 32)) & 1;
                for (int i = 0; i < remainder.Length; i++)
                {
                    uint next = remainder[i] >> 31;
                    remainder[i] = (remainder[i] << 1) | carryBit;
                    carryBit = next;
                }
                if (BigCompare(remainder, extendedModulus) >= 0)
                    BigSubtract(remainder, extendedModulus);
            }

            var result = new uint[words];
            Array.Copy(remainder, result, words);
            return result;
        }

        private static byte[] ModPow65537(byte[] signature, byte[] modulusBytes)
        {
            int words = (modulusBytes.Length + 3) / 4;
            uint[] modulus = BigFromBytes(modulusBytes, words);
            uint[] baseValue = BigFromBytes(signature, words);
            if (BigCompare(baseValue, modulus) >= 0)
                return null;

            uint[] result = baseValue;
            for (int i = 0; i < 16; i++)
                result = BigMultiplyMod(result, result, modulus);
            result = BigMultiplyMod(result, baseValue, modulus);

            var bytes = new byte[modulusBytes.Length];
            for (int i = 0; i < bytes.Length; i++)
            {
                int bit = (bytes.Length - 1 - i) * 8;
                bytes[i] = (byte)(result[bit / 32] >> (bit % 32));
            }
            return bytes;
        }

        private static byte[] TransformCacheData(byte[] data, bool protect)
        {
            DataBlob input = new DataBlob();
            DataBlob entropy = new DataBlob();
            DataBlob output = new DataBlob();
            IntPtr description = IntPtr.Zero;
            try
            {
                input = CreateDataBlob(data);
                entropy = CreateDataBlob(CacheEntropy);
                bool succeeded = protect
                    ? CryptProtectData(
                        ref input,
                        "HooligansBot activation cache",
                        ref entropy,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        0,
                        out output)
                    : CryptUnprotectData(
                        ref input,
                        out description,
                        ref entropy,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        0,
                        out output);
                if (!succeeded)
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                var result = new byte[output.Length];
                Marshal.Copy(output.Data, result, 0, output.Length);
                return result;
            }
            finally
            {
                FreeDataBlob(ref input);
                FreeDataBlob(ref entropy);
                if (output.Data != IntPtr.Zero) LocalFree(output.Data);
                if (description != IntPtr.Zero) LocalFree(description);
            }
        }

        private static DataBlob CreateDataBlob(byte[] data)
        {
            var blob = new DataBlob
            {
                Length = data.Length,
                Data = Marshal.AllocHGlobal(data.Length)
            };
            try
            {
                Marshal.Copy(data, 0, blob.Data, data.Length);
                return blob;
            }
            catch
            {
                FreeDataBlob(ref blob);
                throw;
            }
        }

        private static void FreeDataBlob(ref DataBlob blob)
        {
            if (blob.Data != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(blob.Data);
                blob.Data = IntPtr.Zero;
                blob.Length = 0;
            }
        }

        private static bool IsValidExpiration(string expiresAt)
        {
            DateTime expiration;
            return DateTime.TryParseExact(
                    expiresAt,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out expiration) &&
                expiration.Date > DateTime.UtcNow.Date;
        }

        private static bool IsValidIssueTime(string issuedAt, DateTime now, bool enforceGrace)
        {
            long unixSeconds;
            if (!long.TryParse(issuedAt, NumberStyles.None, CultureInfo.InvariantCulture, out unixSeconds))
                return false;

            try
            {
                DateTime unixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                DateTime issued = unixEpoch.AddSeconds(unixSeconds);
                if (issued > now.Add(MaximumClockSkew)) return false;
                return !enforceGrace || now - issued < OfflineGracePeriod;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }

        private static string CreateNonce()
        {
            return Guid.NewGuid().ToString("N");
        }

        private static string GetMachineId()
        {
            LogInfo("[License] Reading MachineGuid from the 64-bit registry view.");
            string machineGuid = ReadMachineGuidFromRegistryView(RegistryWow64_64Key);
            LogInfo("[License] 64-bit registry lookup completed.");
            if (string.IsNullOrEmpty(machineGuid))
            {
                LogInfo("[License] Reading MachineGuid from the 32-bit registry view.");
                machineGuid = ReadMachineGuidFromRegistryView(RegistryWow64_32Key);
                LogInfo("[License] 32-bit registry lookup completed.");
            }
            if (string.IsNullOrEmpty(machineGuid))
                machineGuid = ReadMachineGuidFromDefaultView();

            string identifier = machineGuid;
            if (string.IsNullOrEmpty(identifier))
            {
                identifier = Environment.MachineName + "|" +
                    Environment.UserName + "|" +
                    Environment.OSVersion.VersionString;
                if (log != null)
                    LogWarning("[License] MachineGuid could not be read; using a local machine fingerprint.");
            }

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(identifier));
                return BitConverter.ToString(hash).Replace("-", string.Empty).ToUpperInvariant();
            }
        }

        private static string ReadMachineGuidFromRegistryView(int viewFlag)
        {
            IntPtr registryKey = IntPtr.Zero;
            try
            {
                LogInfo("[License] Opening Windows registry key.");
                int result = RegOpenKeyEx(
                    HkeyLocalMachine,
                    @"SOFTWARE\Microsoft\Cryptography",
                    0,
                    RegistryQueryValue | viewFlag,
                    out registryKey);
                LogInfo("[License] Registry key open returned " + result + ".");
                if (result != 0) return null;

                byte[] data = new byte[512];
                int dataSize = data.Length;
                int valueType;
                LogInfo("[License] Reading MachineGuid registry value.");
                result = RegQueryValueEx(
                    registryKey,
                    "MachineGuid",
                    IntPtr.Zero,
                    out valueType,
                    data,
                    ref dataSize);
                LogInfo("[License] MachineGuid query returned " + result + ".");
                if (result != 0 ||
                    (valueType != RegistryString && valueType != RegistryExpandString) ||
                    dataSize <= 0 ||
                    dataSize > data.Length)
                    return null;

                return Encoding.Unicode.GetString(data, 0, dataSize).TrimEnd('\0');
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                if (registryKey != IntPtr.Zero)
                    RegCloseKey(registryKey);
            }
        }

        private static string ReadMachineGuidFromDefaultView()
        {
            try
            {
                using (var registryKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Cryptography"))
                {
                    object machineGuid = registryKey != null ? registryKey.GetValue("MachineGuid") : null;
                    return machineGuid != null ? machineGuid.ToString() : null;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IsValidKeyFormat(string key)
        {
            if (key == null || key.Length != 23) return false;
            for (int i = 0; i < key.Length; i++)
            {
                if (i == 5 || i == 11 || i == 17)
                {
                    if (key[i] != '-') return false;
                }
                else if (!((key[i] >= 'A' && key[i] <= 'Z') ||
                    (key[i] >= '0' && key[i] <= '9')))
                {
                    return false;
                }
            }
            return true;
        }

        private static string JsonQuote(string value)
        {
            var escaped = new StringBuilder(value.Length + 2);
            escaped.Append('"');
            foreach (char character in value)
            {
                switch (character)
                {
                    case '"': escaped.Append("\\\""); break;
                    case '\\': escaped.Append("\\\\"); break;
                    case '\b': escaped.Append("\\b"); break;
                    case '\f': escaped.Append("\\f"); break;
                    case '\n': escaped.Append("\\n"); break;
                    case '\r': escaped.Append("\\r"); break;
                    case '\t': escaped.Append("\\t"); break;
                    default:
                        if (character < 0x20)
                            escaped.Append("\\u").Append(((int)character).ToString("x4"));
                        else
                            escaped.Append(character);
                        break;
                }
            }
            escaped.Append('"');
            return escaped.ToString();
        }

        private static string ExtractJsonLiteral(string json, string field)
        {
            int valueStart = FindJsonValueStart(json, field);
            if (valueStart < 0) return null;
            int valueEnd = valueStart;
            while (valueEnd < json.Length &&
                json[valueEnd] != ',' &&
                json[valueEnd] != '}' &&
                !char.IsWhiteSpace(json[valueEnd]))
            {
                valueEnd++;
            }
            return json.Substring(valueStart, valueEnd - valueStart);
        }

        private static string ExtractJsonField(string json, string field)
        {
            int valueStart = FindJsonValueStart(json, field);
            if (valueStart < 0 || valueStart >= json.Length || json[valueStart] != '"')
                return null;

            var value = new StringBuilder();
            for (int i = valueStart + 1; i < json.Length; i++)
            {
                char current = json[i];
                if (current == '"') return value.ToString();
                if (current != '\\')
                {
                    value.Append(current);
                    continue;
                }

                if (++i >= json.Length) return null;
                char escaped = json[i];
                switch (escaped)
                {
                    case '"': value.Append('"'); break;
                    case '\\': value.Append('\\'); break;
                    case '/': value.Append('/'); break;
                    case 'b': value.Append('\b'); break;
                    case 'f': value.Append('\f'); break;
                    case 'n': value.Append('\n'); break;
                    case 'r': value.Append('\r'); break;
                    case 't': value.Append('\t'); break;
                    case 'u':
                        if (i + 4 >= json.Length) return null;
                        int codePoint;
                        if (!int.TryParse(
                            json.Substring(i + 1, 4),
                            NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture,
                            out codePoint))
                        {
                            return null;
                        }
                        value.Append((char)codePoint);
                        i += 4;
                        break;
                    default: return null;
                }
            }
            return null;
        }

        private static int FindJsonValueStart(string json, string field)
        {
            if (string.IsNullOrEmpty(json)) return -1;
            string name = "\"" + field + "\"";
            int fieldStart = json.IndexOf(name, StringComparison.Ordinal);
            if (fieldStart < 0) return -1;

            int colon = json.IndexOf(':', fieldStart + name.Length);
            if (colon < 0) return -1;
            int valueStart = colon + 1;
            while (valueStart < json.Length && char.IsWhiteSpace(json[valueStart]))
                valueStart++;
            return valueStart < json.Length ? valueStart : -1;
        }
    }
}
