using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("ShadowDesk")]
[assembly: AssemblyDescription("Панель удалённой поддержки")]
[assembly: AssemblyProduct("ShadowDesk")]
[assembly: AssemblyVersion("2.2.3.0")]
[assembly: AssemblyFileVersion("2.2.3.0")]

namespace ShadowDesk
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--self-test")
            {
                return RunSelfTest();
            }

            if (args.Length == 2 && args[0] == "--open-management")
            {
                return RunElevatedManagement(args[1]);
            }

            ServicePointManager.SecurityProtocol=(SecurityProtocolType)0;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }

        private static int RunElevatedManagement(string computerName)
        {
            ServicePointManager.SecurityProtocol=(SecurityProtocolType)0;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                if (!ComputerNameValidator.IsValid(computerName))
                    throw new InvalidOperationException("Некорректное имя компьютера");
                if (!ComputerManagementService.IsCurrentProcessElevated())
                {
                    throw new InvalidOperationException(
                        "Вспомогательный процесс не получил права администратора");
                }

                ComputerManagementService.Open(
                    computerName,
                    SettingsStore.Load());
                return 0;
            }
            catch (Exception exception)
            {
                AuditLogger.Log("Error", "ElevatedManagement", exception.Message);
                MessageBox.Show(
                    "Не удалось открыть «Управление компьютером»:\r\n" +
                    exception.Message,
                    "ShadowDesk",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }
        }

        private static int RunSelfTest()
        {
            bool validName = ComputerNameValidator.IsValid("PC-ACCOUNTING-01");
            bool invalidName = !ComputerNameValidator.IsValid("PC 01 /control");
            string arguments = SessionService.BuildMstscArguments("10.20.30.40", 7);
            bool validArguments = arguments ==
                "/admin /shadow:7 /v:10.20.30.40 /control";
            string observeArguments = SessionService.BuildObservationArguments(
                "10.20.30.40",
                7);
            bool validObserveArguments = observeArguments ==
                "/shadow:7 /v:10.20.30.40";
            bool validAdminShare = AdminShareService.BuildPath("PC-ACCOUNTING-01") ==
                                   @"\\PC-ACCOUNTING-01\C$";
            bool validComputerManagement =
                ComputerManagementService.BuildArguments(
                    @"C:\Windows\System32\compmgmt.msc",
                    "PC-ACCOUNTING-01") ==
                "\"C:\\Windows\\System32\\compmgmt.msc\" " +
                "/computer=PC-ACCOUNTING-01";
            bool validManagementHelper =
                ComputerManagementService.BuildHelperArguments(
                    "PC-ACCOUNTING-01") ==
                "--open-management PC-ACCOUNTING-01";
            CredentialParts credential = CredentialParts.Parse(@"DOMAIN\operator");
            bool validCredential = credential.Domain == "DOMAIN" &&
                                   credential.UserName == "operator";
            byte[] testSecret = Encoding.UTF8.GetBytes("shadowdesk-test");
            byte[] encryptedSecret;
            DataProtectionScope testScope = DataProtectionScope.CurrentUser;
            encryptedSecret = ProtectedData.Protect(testSecret, null, testScope);
            byte[] decryptedSecret = ProtectedData.Unprotect(
                encryptedSecret,
                null,
                testScope);
            bool validProtection = testSecret.SequenceEqual(decryptedSecret);
            Array.Clear(testSecret, 0, testSecret.Length);
            Array.Clear(encryptedSecret, 0, encryptedSecret.Length);
            Array.Clear(decryptedSecret, 0, decryptedSecret.Length);
            return MainForm.Matches(0, 3, "pc", "PC-01", "", "") &&
                   MainForm.Matches(1, 1, "иван", "PC-01", "Иванов", "") &&
                   MainForm.Matches(2, 2, "10.1", "PC-01", "", "10.1.1.1") &&
                   !MainForm.Matches(2, 3, "", "PC-01", "", "") &&
                   !MainForm.Matches(0, 1, "other", "PC-01", "", "") &&
                   ComputerNameValidator.IsValid("pc-01.office.local") &&
                   ComputerNameValidator.IsValid("192.0.2.1") &&
                   !ComputerNameValidator.IsValid("pc..local") &&
                   !ComputerNameValidator.IsValid("pc.") &&
                   validName &&
                   invalidName &&
                   validArguments &&
                   validObserveArguments &&
                   validAdminShare &&
                   validComputerManagement &&
                   validManagementHelper &&
                   validCredential &&
                   SessionService.BuildObservationArguments("::1", 1) == "/shadow:1 /v:[::1]" &&
                   validProtection
                ? 0
                : 1;
        }
    }

    internal static class UpdateChecker
    {
        private const string LatestReleaseApi = "https://api.github.com/repos/vovka142/ShadowDesk/releases/latest";
        private const string ReleasesPage = "https://github.com/vovka142/ShadowDesk/releases/latest";

        public static async Task CheckAsync(IWin32Window owner)
        {
            try
            {
                string json = await Task.Run(delegate
                {
                    HttpWebRequest request = (HttpWebRequest)WebRequest.Create(LatestReleaseApi);
                    request.Method = "GET";
                    request.Accept = "application/vnd.github+json";
                    request.UserAgent = "ShadowDesk-UpdateChecker";
                    request.Timeout = 5000;
                    request.ReadWriteTimeout = 5000;
                    using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                    using (Stream stream = response.GetResponseStream())
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                        return reader.ReadToEnd();
                });

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> release = serializer.Deserialize<Dictionary<string, object>>(json);
                if (release == null || !release.ContainsKey("tag_name")) return;
                string tag = Convert.ToString(release["tag_name"]).Trim();
                Version latest;
                if (tag.StartsWith("v", StringComparison.OrdinalIgnoreCase)) tag = tag.Substring(1);
                if (!Version.TryParse(tag, out latest)) return;
                Version current = Assembly.GetExecutingAssembly().GetName().Version;
                if (latest <= current) return;

                string releaseName = release.ContainsKey("name") ? Convert.ToString(release["name"]) : tag;
                string url = release.ContainsKey("html_url") ? Convert.ToString(release["html_url"]) : ReleasesPage;
                DialogResult result = MessageBox.Show(owner,
                    "Доступна новая версия ShadowDesk: " + latest + "\r\n" +
                    "Установлена версия: " + current + "\r\n\r\n" +
                    (String.IsNullOrWhiteSpace(releaseName) ? "" : releaseName + "\r\n\r\n") +
                    "Открыть страницу загрузки?",
                    "Обновление ShadowDesk", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (result == DialogResult.Yes)
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception exception)
            {
                AuditLogger.Log("Info", "UpdateCheck", "Проверка обновлений недоступна: " + exception.Message);
            }
        }
    }

    internal static class AuditLogger
    {
        private static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ShadowDesk");

        private static readonly string FilePath = Path.Combine(DirectoryPath, "shadowdesk.log");

        public static void Log(string level, string category, string message)
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                string line = String.Format("[{0}] [{1}] [{2}] {3}\r\n",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    level.ToUpper(),
                    category,
                    message);
                File.AppendAllText(FilePath, line, Encoding.UTF8);
            }
            catch
            {
            }
        }
    }

    internal sealed class ComputerEntry
    {
        public string ComputerName { get; set; }
        public bool Favorite { get; set; }
    }

    internal sealed class AppSettings
    {
        public bool UseAlternateCredentials { get; set; }
        public string UserName { get; set; }
        public string ProtectedPassword { get; set; }

        public AppSettings Copy()
        {
            return new AppSettings
            {
                UseAlternateCredentials = UseAlternateCredentials,
                UserName = UserName,
                ProtectedPassword = ProtectedPassword
            };
        }
    }

    internal sealed class SessionResult
    {
        public bool NoSessions { get; set; }
        public bool IsAvailable { get; set; }
        public int SessionId { get; set; }
        public string UserName { get; set; }
        public string IpAddress { get; set; }
        public string StationName { get; set; }
        public string Error { get; set; }
        public int? CpuUsage { get; set; }
        public int? RamUsage { get; set; }
        public List<ActiveSessionInfo> ActiveSessions { get; set; }

        public SessionResult()
        {
            ActiveSessions = new List<ActiveSessionInfo>();
        }
    }

    internal sealed class ActiveSessionInfo
    {
        public int SessionId { get; set; }
        public string UserName { get; set; }
        public string StationName { get; set; }
    }

    internal static class ComputerNameValidator
    {
        public static bool IsValid(string value)
        {
            if (String.IsNullOrWhiteSpace(value) || value.Length > 253)
                return false;

            IPAddress parsed;
            if (IPAddress.TryParse(value, out parsed))
                return true;

            string[] labels = value.Split(new char[] { '.' }, StringSplitOptions.None);
            foreach (string label in labels)
            {
                if (label.Length == 0 || label.Length > 63)
                    return false;
                if (label[0] == '-' || label[label.Length - 1] == '-')
                    return false;
                foreach (char character in label)
                {
                    if (!Char.IsLetterOrDigit(character) &&
                        character != '-' &&
                        character != '_')
                    {
                        return false;
                    }
                }
            }

            return true;
        }
    }

    internal static class AtomicFile
    {
        public static void Save(string path, string json)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, json);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }

    internal static class ComputerStore
    {
        private static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ShadowDesk");

        private static readonly string FilePath = Path.Combine(DirectoryPath, "computers.json");

        public static List<ComputerEntry> Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                    return new List<ComputerEntry>();

                string json = File.ReadAllText(FilePath);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                List<ComputerEntry> items =
                    serializer.Deserialize<List<ComputerEntry>>(json) ??
                    new List<ComputerEntry>();

                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                return items
                    .Where(item => item != null &&
                                   ComputerNameValidator.IsValid(item.ComputerName) &&
                                   seen.Add(item.ComputerName))
                    .ToList();
            }
            catch
            {
                return new List<ComputerEntry>();
            }
        }

        public static void Save(IEnumerable<ComputerEntry> entries)
        {
            Directory.CreateDirectory(DirectoryPath);
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            string json = serializer.Serialize(entries.ToList());
            AtomicFile.Save(FilePath, json);
        }
    }

    internal static class SettingsStore
    {
        private static readonly byte[] Entropy =
            Encoding.UTF8.GetBytes("ShadowDesk.AO-UMP.Settings.v1");

        private static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ShadowDesk");

        private static readonly string FilePath = Path.Combine(DirectoryPath, "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                    return new AppSettings();

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                AppSettings settings = serializer.Deserialize<AppSettings>(
                    File.ReadAllText(FilePath));
                return settings ?? new AppSettings();
            }
            catch
            {
                return new AppSettings();
            }
        }

        public static void Save(bool enabled, string userName, string password, AppSettings previous = null)
        {
            byte[] clearBytes = null;
            byte[] protectedBytes = null;
            try
            {
                string protectedPassword = String.Empty;
                if (!enabled) password = String.Empty;
                else if (String.IsNullOrEmpty(password))
                {
                    if (previous == null || String.IsNullOrWhiteSpace(previous.ProtectedPassword) ||
                        !String.Equals(previous.UserName, userName.Trim(), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Введите пароль для этой учётной записи.");
                    protectedPassword = previous.ProtectedPassword;
                }
                if (!String.IsNullOrEmpty(password))
                {
                    clearBytes = Encoding.UTF8.GetBytes(password);
                    protectedBytes = ProtectedData.Protect(
                        clearBytes,
                        Entropy,
                        DataProtectionScope.CurrentUser);
                    protectedPassword = Convert.ToBase64String(protectedBytes);
                }

                AppSettings settings = new AppSettings
                {
                    UseAlternateCredentials = enabled,
                    UserName = userName == null ? String.Empty : userName.Trim(),
                    ProtectedPassword = protectedPassword
                };

                Directory.CreateDirectory(DirectoryPath);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                AtomicFile.Save(FilePath, serializer.Serialize(settings));
            }
            finally
            {
                if (clearBytes != null)
                    Array.Clear(clearBytes, 0, clearBytes.Length);
                if (protectedBytes != null)
                    Array.Clear(protectedBytes, 0, protectedBytes.Length);
            }
        }

        public static string GetPassword(AppSettings settings)
        {
            if (settings == null || String.IsNullOrWhiteSpace(settings.ProtectedPassword))
                return String.Empty;

            byte[] protectedBytes = null;
            byte[] clearBytes = null;
            try
            {
                protectedBytes = Convert.FromBase64String(settings.ProtectedPassword);
                clearBytes = ProtectedData.Unprotect(
                    protectedBytes,
                    Entropy,
                    DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(clearBytes);
            }
            catch (CryptographicException)
            {
                throw new InvalidOperationException(
                    "Сохранённый пароль нельзя расшифровать для текущего пользователя Windows");
            }
            finally
            {
                if (protectedBytes != null)
                    Array.Clear(protectedBytes, 0, protectedBytes.Length);
                if (clearBytes != null)
                    Array.Clear(clearBytes, 0, clearBytes.Length);
            }
        }
    }

    internal sealed class CredentialParts
    {
        public string UserName { get; private set; }
        public string Domain { get; private set; }

        private CredentialParts()
        {
        }

        public static CredentialParts Parse(string account)
        {
            if (String.IsNullOrWhiteSpace(account))
                throw new InvalidOperationException("Не задано имя учётной записи");

            string value = account.Trim();
            int separator = value.IndexOf('\\');
            if (separator > 0 && separator < value.Length - 1)
            {
                return new CredentialParts
                {
                    Domain = value.Substring(0, separator),
                    UserName = value.Substring(separator + 1)
                };
            }

            if (value.IndexOf('@') > 0)
            {
                return new CredentialParts
                {
                    Domain = null,
                    UserName = value
                };
            }

            return new CredentialParts
            {
                Domain = ".",
                UserName = value
            };
        }
    }

    internal static class AlternateCredentials
    {
        private const int Logon32LogonNewCredentials = 9;
        private const int Logon32ProviderWinNt50 = 3;
        private const int LogonNetCredentialsOnly = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size;
            public string Reserved;
            public string Desktop;
            public string Title;
            public int X;
            public int Y;
            public int XSize;
            public int YSize;
            public int XCountChars;
            public int YCountChars;
            public int FillAttribute;
            public int Flags;
            public short ShowWindow;
            public short Reserved2;
            public IntPtr ReservedPointer;
            public IntPtr StandardInput;
            public IntPtr StandardOutput;
            public IntPtr StandardError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr Process;
            public IntPtr Thread;
            public int ProcessId;
            public int ThreadId;
        }

        [DllImport(
            "advapi32.dll",
            EntryPoint = "LogonUserW",
            CharSet = CharSet.Unicode,
            SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool LogonUser(
            string userName,
            string domain,
            IntPtr password,
            int logonType,
            int logonProvider,
            out IntPtr token);

        [DllImport(
            "advapi32.dll",
            EntryPoint = "CreateProcessWithLogonW",
            CharSet = CharSet.Unicode,
            SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessWithLogon(
            string userName,
            string domain,
            IntPtr password,
            int logonFlags,
            string applicationName,
            StringBuilder commandLine,
            int creationFlags,
            IntPtr environment,
            string currentDirectory,
            ref StartupInfo startupInfo,
            out ProcessInformation processInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        public static T RunWithNetworkCredentials<T>(
            string account,
            string password,
            Func<T> action)
        {
            CredentialParts parts = CredentialParts.Parse(account);
            IntPtr passwordPointer = CreatePasswordPointer(password);
            IntPtr token = IntPtr.Zero;

            try
            {
                if (!LogonUser(
                        parts.UserName,
                        parts.Domain,
                        passwordPointer,
                        Logon32LogonNewCredentials,
                        Logon32ProviderWinNt50,
                        out token))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                using (WindowsIdentity identity = new WindowsIdentity(token))
                {
                    WindowsImpersonationContext context = identity.Impersonate();
                    try
                    {
                        return action();
                    }
                    finally
                    {
                        context.Undo();
                        context.Dispose();
                    }
                }
            }
            finally
            {
                if (token != IntPtr.Zero)
                    CloseHandle(token);
                if (passwordPointer != IntPtr.Zero)
                    Marshal.ZeroFreeGlobalAllocUnicode(passwordPointer);
            }
        }

        public static void StartProcessWithNetworkCredentials(
            string applicationPath,
            string arguments,
            string account,
            string password)
        {
            CredentialParts parts = CredentialParts.Parse(account);
            IntPtr passwordPointer = CreatePasswordPointer(password);
            ProcessInformation process = new ProcessInformation();

            try
            {
                StartupInfo startup = new StartupInfo();
                startup.Size = Marshal.SizeOf(typeof(StartupInfo));
                StringBuilder commandLine = new StringBuilder(
                    "\"" + applicationPath + "\" " + arguments);

                if (!CreateProcessWithLogon(
                        parts.UserName,
                        parts.Domain,
                        passwordPointer,
                        LogonNetCredentialsOnly,
                        applicationPath,
                        commandLine,
                        0,
                        IntPtr.Zero,
                        Path.GetDirectoryName(applicationPath),
                        ref startup,
                        out process))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
            }
            finally
            {
                if (process.Thread != IntPtr.Zero)
                    CloseHandle(process.Thread);
                if (process.Process != IntPtr.Zero)
                    CloseHandle(process.Process);
                if (passwordPointer != IntPtr.Zero)
                    Marshal.ZeroFreeGlobalAllocUnicode(passwordPointer);
            }
        }

        internal static IntPtr CreatePasswordPointer(string password)
        {
            if (String.IsNullOrEmpty(password))
                throw new InvalidOperationException("Не задан пароль учётной записи");

            using (SecureString securePassword = new SecureString())
            {
                foreach (char character in password)
                    securePassword.AppendChar(character);
                securePassword.MakeReadOnly();
                return Marshal.SecureStringToGlobalAllocUnicode(securePassword);
            }
        }
    }

    internal static class AdminShareService
    {
        private const int ResourceTypeDisk = 1;
        private const int ConnectTemporary = 0x00000004;
        private const int ErrorAlreadyAssigned = 85;
        private const int ErrorDeviceAlreadyRemembered = 1202;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NetworkResource
        {
            public int Scope;
            public int Type;
            public int DisplayType;
            public int Usage;
            public string LocalName;
            public string RemoteName;
            public string Comment;
            public string Provider;
        }

        [DllImport(
            "mpr.dll",
            EntryPoint = "WNetAddConnection2W",
            CharSet = CharSet.Unicode)]
        private static extern int WNetAddConnection2(
            ref NetworkResource networkResource,
            IntPtr password,
            string userName,
            int flags);

        public static string BuildPath(string computerName)
        {
            if (!ComputerNameValidator.IsValid(computerName))
                throw new InvalidOperationException("Некорректное имя компьютера");

            string host = computerName;
            IPAddress address;
            if (IPAddress.TryParse(computerName, out address) &&
                address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                host = address
                    .ToString()
                    .Replace("%", "s")
                    .Replace(":", "-") +
                    ".ipv6-literal.net";
            }

            return @"\\" + host + @"\C$";
        }

        public static void Open(string computerName, AppSettings settings)
        {
            string path = BuildPath(computerName);
            string explorerPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "explorer.exe");
            string explorerArguments = "/separate,\"" + path + "\"";

            if (settings == null || !settings.UseAlternateCredentials)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = explorerPath,
                    Arguments = explorerArguments,
                    UseShellExecute = true
                });
                return;
            }

            string password = SettingsStore.GetPassword(settings);
            IntPtr passwordPointer = IntPtr.Zero;
            try
            {
                passwordPointer = AlternateCredentials.CreatePasswordPointer(password);
                NetworkResource resource = new NetworkResource
                {
                    Type = ResourceTypeDisk,
                    RemoteName = path
                };

                int result = WNetAddConnection2(
                    ref resource,
                    passwordPointer,
                    settings.UserName,
                    ConnectTemporary);

                if (result != 0 &&
                    result != ErrorAlreadyAssigned &&
                    result != ErrorDeviceAlreadyRemembered)
                {
                    throw CreateConnectionException(result, computerName);
                }

                Marshal.ZeroFreeGlobalAllocUnicode(passwordPointer);
                passwordPointer = IntPtr.Zero;

                Process.Start(new ProcessStartInfo
                {
                    FileName = explorerPath,
                    Arguments = explorerArguments,
                    UseShellExecute = true
                });
            }
            finally
            {
                password = null;
                if (passwordPointer != IntPtr.Zero)
                    Marshal.ZeroFreeGlobalAllocUnicode(passwordPointer);
            }
        }

        private static Exception CreateConnectionException(
            int errorCode,
            string computerName)
        {
            switch (errorCode)
            {
                case 5:
                    return new InvalidOperationException(
                        "Нет административного доступа к диску C$ на «" +
                        computerName + "»");
                case 53:
                case 67:
                    return new InvalidOperationException(
                        "Сетевой путь \\\\" + computerName + "\\C$ не найден");
                case 1219:
                    return new InvalidOperationException(
                        "Windows уже подключена к этому компьютеру с другой " +
                        "учётной записью. Сначала отключите существующее SMB-соединение.");
                case 1326:
                    return new InvalidOperationException(
                        "Неверное имя пользователя или пароль");
                case 1385:
                    return new InvalidOperationException(
                        "Удалённый компьютер запретил этой учётной записи " +
                        "сетевой вход. Проверьте политики «Доступ к компьютеру " +
                        "из сети» и «Отказ в доступе к компьютеру из сети».");
                default:
                    return new Win32Exception(errorCode);
            }
        }
    }

    internal static class ComputerManagementService
    {
        public static string BuildHelperArguments(string computerName)
        {
            if (!ComputerNameValidator.IsValid(computerName))
                throw new InvalidOperationException("Некорректное имя компьютера");

            return "--open-management " + computerName;
        }

        public static bool IsCurrentProcessElevated()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public static void RequestElevatedOpen(string computerName)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Application.ExecutablePath,
                Arguments = BuildHelperArguments(computerName),
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                Verb = "runas",
                UseShellExecute = true
            });
        }

        public static string BuildArguments(
            string consolePath,
            string computerName)
        {
            if (!ComputerNameValidator.IsValid(computerName))
                throw new InvalidOperationException("Некорректное имя компьютера");

            return "\"" + consolePath + "\" /computer=" + computerName;
        }

        public static void Open(string computerName, AppSettings settings)
        {
            string systemPath = Environment.GetFolderPath(
                Environment.SpecialFolder.System);
            string mmcPath = Path.Combine(systemPath, "mmc.exe");
            string consolePath = Path.Combine(systemPath, "compmgmt.msc");
            string arguments = BuildArguments(consolePath, computerName);

            if (settings != null && settings.UseAlternateCredentials)
            {
                string password = SettingsStore.GetPassword(settings);
                try
                {
                    AlternateCredentials.StartProcessWithNetworkCredentials(
                        mmcPath,
                        arguments,
                        settings.UserName,
                        password);
                }
                finally
                {
                    password = null;
                }

                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = mmcPath,
                Arguments = arguments,
                UseShellExecute = true
            });
        }
    }

    internal static class SessionService
    {
        public static SessionResult GetActiveSession(
            string computerName,
            AppSettings settings)
        {
            if (settings == null || !settings.UseAlternateCredentials)
                return GetActiveSession(computerName);

            try
            {
                string password = SettingsStore.GetPassword(settings);
                try
                {
                    return AlternateCredentials.RunWithNetworkCredentials(
                        settings.UserName,
                        password,
                        () => GetActiveSession(computerName));
                }
                finally
                {
                    password = null;
                }
            }
            catch (Exception exception)
            {
                return new SessionResult
                {
                    IsAvailable = false,
                    Error = ToFriendlyError(exception)
                };
            }
        }

        public static SessionResult GetActiveSession(string computerName)
        {
            try
            {
                string ipAddress = ResolveAddress(computerName);
                int? cpu = null;
                int? ram = null;

                try
                {
                    ManagementScope scope = new ManagementScope("\\\\" + computerName + "\\root\\cimv2");
                    scope.Connect();

                    ObjectQuery cpuQuery = new ObjectQuery("SELECT LoadPercentage FROM Win32_Processor");
                    using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(scope, cpuQuery))
                    {
                        foreach (ManagementObject obj in searcher.Get())
                        {
                            if (obj["LoadPercentage"] != null)
                                cpu = Convert.ToInt32(obj["LoadPercentage"]);
                        }
                    }

                    ObjectQuery osQuery = new ObjectQuery("SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem");
                    using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(scope, osQuery))
                    {
                        foreach (ManagementObject obj in searcher.Get())
                        {
                            ulong total = Convert.ToUInt64(obj["TotalVisibleMemorySize"]);
                            ulong free = Convert.ToUInt64(obj["FreePhysicalMemory"]);
                            if (total > 0)
                            {
                                ram = (int)(100 - (free * 100 / total));
                            }
                        }
                    }
                }
                catch
                {
                }

                IList<WtsSession> sessions = WtsApi.GetSessions(computerName);

                List<ActiveSessionInfo> activeSessions = sessions
                    .Where(session => session.State == WtsConnectState.Active &&
                                      !String.IsNullOrWhiteSpace(session.UserName))
                    .OrderBy(session =>
                        String.Equals(session.StationName, "console",
                            StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(session => session.SessionId)
                    .Select(s => new ActiveSessionInfo
                    {
                        SessionId = s.SessionId,
                        UserName = s.UserName,
                        StationName = s.StationName
                    })
                    .ToList();

                if (activeSessions.Count == 0)
                {
                    return new SessionResult
                    {
                        IsAvailable = false,
                        IpAddress = ipAddress,
                        CpuUsage = cpu,
                        RamUsage = ram,
                        NoSessions = true,
                        Error = "Активные пользовательские сессии не найдены"
                    };
                }

                ActiveSessionInfo primary = activeSessions[0];

                return new SessionResult
                {
                    IsAvailable = true,
                    SessionId = primary.SessionId,
                    UserName = primary.UserName,
                    IpAddress = ipAddress,
                    StationName = primary.StationName,
                    CpuUsage = cpu,
                    RamUsage = ram,
                    ActiveSessions = activeSessions
                };
            }
            catch (Exception exception)
            {
                return new SessionResult
                {
                    IsAvailable = false,
                    Error = ToFriendlyError(exception)
                };
            }
        }

        private static string ResolveAddress(string computerName)
        {
            IPAddress literal;
            if (IPAddress.TryParse(computerName, out literal))
                return literal.ToString();

            IPAddress[] addresses = Dns.GetHostAddresses(computerName);
            IPAddress address = addresses.FirstOrDefault(item =>
                item.AddressFamily == AddressFamily.InterNetwork);

            if (address == null)
                address = addresses.FirstOrDefault();
            if (address == null)
                throw new InvalidOperationException("DNS не вернул адрес компьютера");

            return address.ToString();
        }

        private static string ToFriendlyError(Exception exception)
        {
            Win32Exception win32 = exception as Win32Exception;
            if (win32 != null)
            {
                switch (win32.NativeErrorCode)
                {
                    case 5:
                        return "Нет доступа к удалённым сессиям";
                    case 53:
                        return "Сетевой путь не найден";
                    case 1722:
                        return "RPC-сервер недоступен";
                    case 1726:
                        return "Ошибка удалённого вызова RPC";
                    case 1326:
                        return "Неверное имя пользователя или пароль";
                    case 1385:
                        return "Учётной записи не разрешён требуемый тип входа";
                }
            }

            if (exception is SocketException)
                return "Имя компьютера не найдено в сети";

            return String.IsNullOrWhiteSpace(exception.Message)
                ? "Не удалось получить активную сессию"
                : exception.Message;
        }

        public static string BuildMstscArguments(string ipAddress, int sessionId)
        {
            string target = ipAddress;
            IPAddress parsed;
            if (IPAddress.TryParse(ipAddress, out parsed) &&
                parsed.AddressFamily == AddressFamily.InterNetworkV6)
            {
                target = "[" + ipAddress + "]";
            }

            return String.Format(
                "/admin /shadow:{0} /v:{1} /control",
                sessionId,
                target);
        }

        public static string BuildObservationArguments(
            string ipAddress,
            int sessionId)
        {
            string target = FormatTarget(ipAddress);
            return String.Format(
                "/shadow:{0} /v:{1}",
                sessionId,
                target);
        }

        public static void StartShadowConnection(
            SessionResult session,
            int specificSessionId,
            AppSettings settings)
        {
            AuditLogger.Log("Info", "ShadowConnect", String.Format("IP: {0}, Session: {1}", session.IpAddress, specificSessionId));
            StartMstsc(
                session,
                settings,
                BuildMstscArguments(session.IpAddress, specificSessionId));
        }

        public static void StartShadowObservation(
            SessionResult session,
            int specificSessionId,
            AppSettings settings)
        {
            AuditLogger.Log("Info", "ShadowObserve", String.Format("IP: {0}, Session: {1}", session.IpAddress, specificSessionId));
            StartMstsc(
                session,
                settings,
                BuildObservationArguments(session.IpAddress, specificSessionId));
        }

        private static void StartMstsc(
            SessionResult session,
            AppSettings settings,
            string arguments)
        {
            string mstscPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "mstsc.exe");

            if (settings != null && settings.UseAlternateCredentials)
            {
                string password = SettingsStore.GetPassword(settings);
                try
                {
                    AlternateCredentials.StartProcessWithNetworkCredentials(
                        mstscPath,
                        arguments,
                        settings.UserName,
                        password);
                }
                finally
                {
                    password = null;
                }

                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = mstscPath,
                Arguments = arguments,
                UseShellExecute = true
            });
        }

        private static string FormatTarget(string ipAddress)
        {
            IPAddress parsed;
            if (IPAddress.TryParse(ipAddress, out parsed) &&
                parsed.AddressFamily == AddressFamily.InterNetworkV6)
            {
                return "[" + ipAddress + "]";
            }

            return ipAddress;
        }
    }

    internal enum WtsConnectState
    {
        Active,
        Connected,
        ConnectQuery,
        Shadow,
        Disconnected,
        Idle,
        Listen,
        Reset,
        Down,
        Init
    }

    internal sealed class WtsSession
    {
        public int SessionId { get; set; }
        public string StationName { get; set; }
        public WtsConnectState State { get; set; }
        public string UserName { get; set; }
    }

    internal static class WtsApi
    {
        private enum WtsInfoClass
        {
            InitialProgram,
            ApplicationName,
            WorkingDirectory,
            OEMId,
            SessionId,
            UserName,
            WinStationName,
            DomainName
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSessionInfo
        {
            public int SessionId;
            public IntPtr StationName;
            public WtsConnectState State;
        }

        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr WTSOpenServer(string serverName);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSCloseServer(IntPtr serverHandle);

        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSEnumerateSessions(
            IntPtr serverHandle,
            int reserved,
            int version,
            out IntPtr sessionInfo,
            out int count);

        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSQuerySessionInformation(
            IntPtr serverHandle,
            int sessionId,
            WtsInfoClass infoClass,
            out IntPtr buffer,
            out int bytesReturned);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr memory);

        public static IList<WtsSession> GetSessions(string computerName)
        {
            IntPtr server = WTSOpenServer(computerName);
            if (server == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            IntPtr buffer = IntPtr.Zero;
            try
            {
                int count;
                if (!WTSEnumerateSessions(server, 0, 1, out buffer, out count))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                List<WtsSession> result = new List<WtsSession>();
                int itemSize = Marshal.SizeOf(typeof(NativeSessionInfo));
                long current = buffer.ToInt64();

                for (int index = 0; index < count; index++)
                {
                    IntPtr itemPointer = new IntPtr(current + index * itemSize);
                    NativeSessionInfo native = (NativeSessionInfo)Marshal.PtrToStructure(
                        itemPointer,
                        typeof(NativeSessionInfo));

                    string station = native.StationName == IntPtr.Zero
                        ? String.Empty
                        : Marshal.PtrToStringUni(native.StationName);
                    string user = QueryString(server, native.SessionId, WtsInfoClass.UserName);
                    string domain = QueryString(server, native.SessionId, WtsInfoClass.DomainName);

                    if (!String.IsNullOrWhiteSpace(domain) &&
                        !String.IsNullOrWhiteSpace(user))
                    {
                        user = domain + "\\" + user;
                    }

                    result.Add(new WtsSession
                    {
                        SessionId = native.SessionId,
                        StationName = station,
                        State = native.State,
                        UserName = user
                    });
                }

                return result;
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                    WTSFreeMemory(buffer);
                WTSCloseServer(server);
            }
        }

        private static string QueryString(
            IntPtr server,
            int sessionId,
            WtsInfoClass infoClass)
        {
            IntPtr buffer;
            int bytes;
            if (!WTSQuerySessionInformation(
                    server,
                    sessionId,
                    infoClass,
                    out buffer,
                    out bytes))
            {
                return String.Empty;
            }

            try
            {
                return buffer == IntPtr.Zero ? String.Empty : Marshal.PtrToStringUni(buffer);
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                    WTSFreeMemory(buffer);
            }
        }
    }

    internal sealed class MainForm : Form
    {
        private FlowLayoutPanel cardsPanel;
        private int filter;
        private readonly string[] filters = { "Компьютеры", "Активные", "Свободные", "Ошибки", "Избранное" };
        private readonly List<Button> tabs = new List<Button>();
        private bool refreshing;

        private TextBox searchBox;
        private Button addButton;
        private Button settingsButton;
        private Button refreshAllButton;
        private CheckBox autoRefreshBox;
        private Label countLabel;
        private Label emptyLabel;
        private ToolTip toolTip;
        private Timer autoRefreshTimer;
        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private List<ComputerEntry> entries;
        private List<ComputerCard> cards;
        private AppSettings settings;

        public MainForm()
        {
            entries = ComputerStore.Load();
            cards = new List<ComputerCard>();
            settings = SettingsStore.Load();
            toolTip = new ToolTip();

            Text = "ShadowDesk 2.2.2  /  Удалённая поддержка";
            AutoScaleMode=AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(994, 654);
            Rectangle work=Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(Math.Min(1300,work.Width-24), Math.Min(822,work.Height-24));
            BackColor = Color.FromArgb(243, 246, 249);
            Font = new Font("Segoe UI", 9F);

            Panel sidebar = CreateSidebar();
            Panel topbar = CreateTopbar();

            cardsPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = Color.FromArgb(243, 246, 249),
                Padding = new Padding(10,0,6,0),
                FlowDirection=FlowDirection.TopDown,
                WrapContents = false
            };

            Panel contentWrapper = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(243, 246, 249)
            };
            cardsPanel.BackColor=Color.White;
            CreateWorkspace(contentWrapper);
            contentWrapper.Controls.Add(topbar);

            Controls.Add(contentWrapper);
            Controls.Add(sidebar);

            emptyLabel = new Label
            {
                AutoSize = false,
                Size = new Size(420, 80),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI", 11F),
                ForeColor = Color.FromArgb(112, 124, 140),
                Text = "Нет добавленных узлов.\r\nВведите имя компьютера или IP-адрес слева."
            };

            autoRefreshTimer = new Timer { Interval = 30000 };
            autoRefreshTimer.Tick += async delegate { await RefreshAllAsync(); };

            trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("Развернуть", null, delegate { Show(); WindowState = FormWindowState.Normal; });
            trayMenu.Items.Add("Выход", null, delegate { trayIcon.Visible = false; Application.Exit(); });

            trayIcon = new NotifyIcon
            {
                Icon = SystemIcons.Application,
                ContextMenuStrip = trayMenu,
                Text = "ShadowDesk • Поддержка",
                Visible = true
            };
            trayIcon.DoubleClick += delegate { Show(); WindowState = FormWindowState.Normal; };

            foreach (ComputerEntry entry in entries)
                AddCard(entry);

            SortRows();
            UpdateEmptyState();
            UpdateCredentialStatus();
            Shown += MainFormShown;
            Resize += MainFormResize;
            cardsPanel.SizeChanged += delegate { FitCards(); };
            FormClosed += delegate {
                autoRefreshTimer.Dispose();
                trayIcon.Dispose();
                trayMenu.Dispose();
                toolTip.Dispose();
                emptyLabel.Dispose();
            };
            FitCards();
        }

        private ComputerCard selected;
        private Panel list, detail;
        private Button connect, more, star, sort;
        private bool descending;

        private static Label Caption(string text,int x,int y,int size,bool bold)
        {
            return new Label {Text=text, Location=new Point(x,y), AutoSize=true,
                ForeColor=Palette.Ink, Font=Palette.FontOf(size,bold)};
        }

        private Panel CreateSidebar()
        {
            Panel p = new Panel { Dock=DockStyle.Left, Width=220, BackColor=Palette.Side };
            p.Controls.Add(Caption("ShadowDesk",49,23,21,true));
            p.Paint += delegate(object sender, PaintEventArgs e) {
                using(Pen pen=new Pen(Palette.Blue,2)) {
                    e.Graphics.DrawRectangle(pen,17,31,20,13);
                    e.Graphics.DrawRectangle(pen,23,26,20,13);
                    e.Graphics.DrawLine(pen,23,48,33,48);
                }
                e.Graphics.DrawLine(Pens.Gainsboro,16,75,204,75);
                e.Graphics.DrawLine(Pens.Gainsboro,16,334,204,334);
            };
            for(int i=0;i<filters.Length;i++){
                int index=i;
                Button b=Palette.Button("",192,40);
                b.TextAlign=ContentAlignment.MiddleLeft;
                b.Padding=new Padding(8,0,0,0);
                b.Location=new Point(14,96+i*45);
                b.Click+=delegate {filter=index;UpdateEmptyState();};
                tabs.Add(b);
                p.Controls.Add(b);
            }
            p.AutoScroll=true;
            p.Controls.Add(Caption("GLPI",19,346,14,true));
            string[] names={"Заявки","Отчёты","Пользователи","Группы","Оборудование","Настроить GLPI"};
            for(int i=0;i<names.Length;i++){
                int page=i;
                Button b=Palette.Button(names[i],192,32);
                b.TextAlign=ContentAlignment.MiddleLeft;b.Padding=new Padding(8,0,0,0);
                b.Location=new Point(12,370+i*33);
                b.Click+=delegate {OpenGlpi(page,null);};
                p.Controls.Add(b);
            }
            autoRefreshBox=new CheckBox { Text="Автообновление  ·  30 с",AutoSize=true,Location=new Point(18,580),Font=Palette.FontOf(13,false) };
            autoRefreshBox.CheckedChanged+=AutoRefreshBoxCheckedChanged;
            p.Controls.Add(autoRefreshBox);
            settingsButton=Palette.Button("Настройки доступа",190,36);
            settingsButton.Location=new Point(10,612);
            settingsButton.Click+=SettingsButtonClick;
            p.Controls.Add(settingsButton);
            return p;
        }

        private Panel CreateTopbar()
        {
            Panel p=new Panel { Dock=DockStyle.Top, Height=76, BackColor=Color.White };
            p.Controls.Add(Caption("Компьютеры",19,19,26,true));
            searchBox=new TextBox { Width=198, Font=Palette.FontOf(16,false),AccessibleName="Поиск" };
            NativeUi.SetCueText(searchBox,"Поиск");
            searchBox.TextChanged+=SearchBoxTextChanged;
            p.Controls.Add(searchBox);
            addButton=Palette.Button("＋  Добавить",123,36);
            addButton.Click+=AddButtonClick;
            p.Controls.Add(addButton);
            refreshAllButton=Palette.Button("↻  Обновить",128,36);
            refreshAllButton.Click+=RefreshAllButtonClick;
            p.Controls.Add(refreshAllButton);
            p.Resize+=delegate {
                searchBox.Location=new Point(p.Width-492,25);
                addButton.Location=new Point(p.Width-278,19);
                refreshAllButton.Location=new Point(p.Width-146,19);
            };
            p.Paint+=delegate(object sender,PaintEventArgs e){e.Graphics.DrawLine(Pens.Gainsboro,0,75,p.Width,75);};
            return p;
        }

        private void CreateWorkspace(Panel host)
        {
            list=new Panel { Dock=DockStyle.Left, Width=440, BackColor=Color.White };
            Panel header=new Panel { Dock=DockStyle.Top, Height=53 };
            countLabel=Caption("",18,17,14,false);
            header.Controls.Add(countLabel);
            sort=Palette.Button("По имени  ↑",122,32);
            header.Controls.Add(sort);
            header.Resize+=delegate {sort.Location=new Point(header.Width-139,10);};
            sort.Click+=delegate {
                descending=!descending;
                sort.Text=descending?"По имени  ↓":"По имени  ↑";
                SortRows();
                if(selected!=null)cardsPanel.ScrollControlIntoView(selected);
            };
            list.Controls.Add(cardsPanel);
            list.Controls.Add(header);
            detail=new BrandHeaderPanel {Dock=DockStyle.Fill,BackColor=Color.White};
            detail.Paint+=delegate(object sender,PaintEventArgs e){
                Palette.Detail(e.Graphics,detail.Width,detail.Height,selected==null?null:selected.Info);
            };
            connect=Palette.Button("Подключиться",182,44);
            connect.BackColor=Palette.Blue;connect.ForeColor=Color.White;
            connect.FlatAppearance.MouseOverBackColor=Color.FromArgb(0,83,213);
            connect.FlatAppearance.MouseDownBackColor=Color.Navy;
            connect.Click+=delegate {if(selected!=null)CardConnectRequested(selected,EventArgs.Empty);};
            more=Palette.Button("•••",50,44);
            more.AccessibleName="Другие действия";
            more.Click+=ShowActions;
            star=Palette.Button("☆",42,38);
            star.Font=Palette.FontOf(22,false);
            star.AccessibleName="Изменить избранное";
            star.Click+=delegate {
                if(selected==null)return;
                selected.Entry.Favorite=!selected.Entry.Favorite;
                PersistEntries();UpdateEmptyState();
            };
            detail.Controls.AddRange(new Control[]{connect,more,star});
            detail.Resize+=delegate {
                connect.Location=new Point(detail.Width/2-121,detail.Height-72);
                more.Location=new Point(connect.Right+10,connect.Top);
                star.Location=new Point(detail.Width-59,14);
            };
            host.Controls.Add(detail);
            host.Controls.Add(list);
            host.Resize+=delegate {list.Width=Math.Max(362,Math.Min(590,(int)(host.Width*0.47)));};
        }

        private GlpiWindow glpi;
        private void OpenGlpi(int page,string name){
            if(glpi==null||glpi.IsDisposed)glpi=new GlpiWindow();
            if(!glpi.Visible)glpi.Show(this);
            if(glpi.WindowState==FormWindowState.Minimized)glpi.WindowState=FormWindowState.Normal;
            glpi.Activate();glpi.OpenPage(page,name);
        }

        private void ShowActions(object sender,EventArgs args)
        {
            ComputerCard c=selected;
            if(c==null)return;
            ContextMenuStrip menu=new ContextMenuStrip();
            if(c.Info.SessionCount>1)
                menu.Items.Add("Список сеансов",null,delegate {
                    if(!c.IsDisposed)c.ChooseSession(c.Sessions,"Готово",delegate {});
                });
            menu.Items.Add("Создать заявку GLPI",null,delegate {OpenGlpi(0,c.ComputerName);});
            menu.Items.Add("Наблюдение",null,delegate {if(!c.IsDisposed)CardObserveRequested(c,args);}).Enabled=c.StateIndex==1&&!c.IsLoading;
            menu.Items.Add("Обновить узел",null,delegate {if(!c.IsDisposed)CardRefreshRequested(c,args);}).Enabled=!c.IsLoading;
            menu.Items.Add("Открыть диск C$",null,delegate {if(!c.IsDisposed)CardOpenDriveRequested(c,args);}).Enabled=!c.IsDriveBusy;
            menu.Items.Add("Управление компьютером",null,delegate {if(!c.IsDisposed)CardOpenManagementRequested(c,args);}).Enabled=!c.IsManagementBusy;
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Удалить из списка",null,delegate {if(!c.IsDisposed)CardRemoveRequested(c,args);});
            menu.Closed+=delegate {if(IsHandleCreated)BeginInvoke(new Action(menu.Dispose));};
            menu.Show(more,new Point(more.Width,0),ToolStripDropDownDirection.AboveLeft);
        }

        private void Pick(ComputerCard c)
        {
            if(selected!=null&&!selected.IsDisposed&&selected!=c){selected.Chosen=false;selected.Invalidate();}
            selected=c;
            if(c!=null){c.Chosen=true;c.Invalidate();}
            star.Visible=connect.Visible=more.Visible=c!=null;
            connect.Enabled=c!=null&&c.StateIndex==1&&!c.IsLoading;
            toolTip.SetToolTip(detail,c==null?null:c.ComputerName+"\n"+c.Info.Summary+c.Info.Error);
            star.Text=c!=null&&c.Entry.Favorite?"★":"☆";
            star.ForeColor=Palette.Blue;
            detail.Invalidate();
        }

        private void SortRows()
        {
            cardsPanel.SuspendLayout();
            int i=0;
            foreach(var c in descending?cards.OrderByDescending(x=>x.ComputerName,StringComparer.OrdinalIgnoreCase):
                cards.OrderBy(x=>x.ComputerName,StringComparer.OrdinalIgnoreCase))
                cardsPanel.Controls.SetChildIndex(c,i++);
            cardsPanel.ResumeLayout();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == (Keys.Control | Keys.F)) { searchBox.Focus(); searchBox.SelectAll(); return true; }
            if (key == Keys.F5) { refreshAllButton.PerformClick(); return true; }
            if (key == Keys.Escape) { filter = 0; searchBox.Clear(); UpdateEmptyState(); return true; }
            return base.ProcessCmdKey(ref msg, key);
        }

        private void FitCards()
        {
            int width=Math.Max(200,cardsPanel.Width-cardsPanel.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-2);
            if(emptyLabel!=null)emptyLabel.Width=width;
            cardsPanel.SuspendLayout();
            foreach (ComputerCard card in cards) card.Width = width;
            cardsPanel.ResumeLayout();
        }

        private async void MainFormShown(object sender, EventArgs e)
        {
            FitCards();
            await RefreshAllAsync();
            await UpdateChecker.CheckAsync(this);
        }

        private void MainFormResize(object sender, EventArgs e)
        {
            if (trayIcon != null && WindowState == FormWindowState.Minimized)
            {
                Hide();
                trayIcon.ShowBalloonTip(2000, "ShadowDesk", "Панель свернута в системный трей.", ToolTipIcon.Info);
            }
        }

        private void AutoRefreshBoxCheckedChanged(object sender, EventArgs e)
        {
            if (autoRefreshBox.Checked)
            {
                autoRefreshTimer.Start();
                AuditLogger.Log("Info", "AutoRefresh", "Автообновление включено.");
            }
            else
            {
                autoRefreshTimer.Stop();
                AuditLogger.Log("Info", "AutoRefresh", "Автообновление выключено.");
            }
        }

        private void SearchBoxTextChanged(object sender, EventArgs e)
        {
            UpdateEmptyState();
        }

        private void AddButtonClick(object sender,EventArgs e)
        {
            using(Form dialog=new Form { Text="Добавить компьютер", ClientSize=new Size(400,165),
                StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
                MaximizeBox=false,MinimizeBox=false,BackColor=Color.White })
            {
                dialog.Controls.Add(Caption("Имя компьютера или IP-адрес",20,18,15,true));
                TextBox input=new TextBox {Location=new Point(22,52),Width=354,Font=Palette.FontOf(16,false)};
                Button ok=Palette.Button("Добавить",125,36);
                ok.Location=new Point(251,105);
                ok.DialogResult=DialogResult.OK;
                Button cancel=Palette.Button("Отмена",106,36);
                cancel.Location=new Point(134,105);cancel.DialogResult=DialogResult.Cancel;
                dialog.Controls.AddRange(new Control[]{input,ok,cancel});
                dialog.AcceptButton=ok;dialog.CancelButton=cancel;
                while(dialog.ShowDialog(this)==DialogResult.OK){
                    string name=input.Text.Trim();
                    if(!ComputerNameValidator.IsValid(name)){
                        MessageBox.Show(this,"Проверьте имя компьютера или IP-адрес.","ShadowDesk");
                        input.SelectAll();continue;
                    }
                    filter=0;searchBox.Clear();
                    ComputerCard card=cards.FirstOrDefault(c=>String.Equals(c.ComputerName,name,StringComparison.OrdinalIgnoreCase));
                    if(card==null){
                        var entry=new ComputerEntry {ComputerName=name};
                        entries.Add(entry);card=AddCard(entry);
                        FitCards();SortRows();PersistEntries();BeginRefreshCard(card);
                    }
                    UpdateEmptyState();Pick(card);cardsPanel.ScrollControlIntoView(card);
                    break;
                }
            }
        }

        private async void BeginRefreshCard(ComputerCard card)
        {
            await RefreshCardAsync(card);
        }

        private ComputerCard AddCard(ComputerEntry entry)
        {
            ComputerCard card=new ComputerCard(entry);
            card.Click+=delegate {Pick(card);};
            cards.Add(card);
            cardsPanel.Controls.Add(card);
            return card;
        }

        private async void CardRefreshRequested(object sender, EventArgs e)
        {
            await RefreshCardAsync((ComputerCard)sender);
        }

        private async void CardConnectRequested(object sender,EventArgs e)
        {
            await StartSelected((ComputerCard)sender,false);
        }
        private async void CardObserveRequested(object sender,EventArgs e)
        {
            await StartSelected((ComputerCard)sender,true);
        }
        private async Task StartSelected(ComputerCard card,bool observe)
        {
            SessionResult session=await RefreshCardAsync(card);
            if(selected!=card||session==null||!session.IsAvailable||session.ActiveSessions.Count==0)return;
            ActiveSessionInfo choice=null;
            if(session.ActiveSessions.Count==1)choice=session.ActiveSessions[0];
            else {
                bool wasRunning=autoRefreshTimer.Enabled;
                autoRefreshTimer.Stop();
                try{card.ChooseSession(session.ActiveSessions,observe?"Наблюдение":"Подключиться",s=>choice=s);}
                finally{if(wasRunning&&!IsDisposed)autoRefreshTimer.Start();}
                if(choice==null||selected!=card)return;
                string originalIp=session.IpAddress;
                session=await RefreshCardAsync(card);
                if(session==null||selected!=card)return;
                if(!session.IsAvailable||session.IpAddress!=originalIp||!session.ActiveSessions.Any(s=>
                    s.SessionId==choice.SessionId&&String.Equals(s.UserName,choice.UserName,StringComparison.OrdinalIgnoreCase))){
                    MessageBox.Show(this,"Выбранный сеанс изменился. Выберите пользователя заново.","ShadowDesk");
                    return;
                }
            }
            ExecuteConnect(session,choice.SessionId,observe);
        }

        private void ExecuteConnect(SessionResult session, int sessionId, bool isObservation)
        {
            try
            {
                if (isObservation)
                    SessionService.StartShadowObservation(session, sessionId, settings.Copy());
                else
                    SessionService.StartShadowConnection(session, sessionId, settings.Copy());
            }
            catch (Exception exception)
            {
                AuditLogger.Log("Error", "ExecuteConnect", exception.Message);
                MessageBox.Show(
                    this,
                    "Не удалось запустить mstsc.exe:\r\n" + exception.Message,
                    "Ошибка запуска",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private async void CardOpenDriveRequested(object sender, EventArgs e)
        {
            ComputerCard card = (ComputerCard)sender;
            if (card.IsDriveBusy)
                return;

            card.SetDriveBusy(true);
            AppSettings driveSettings = settings.Copy();
            try
            {
                await Task.Run(
                    () => AdminShareService.Open(
                        card.ComputerName,
                        driveSettings));
            }
            catch (Exception exception)
            {
                AuditLogger.Log("Error", "OpenDrive", exception.Message);
                MessageBox.Show(
                    this,
                    "Не удалось открыть административный диск:\r\n" +
                    exception.Message,
                    "Диск C$",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            finally
            {
                if (!card.IsDisposed)
                    card.SetDriveBusy(false);
            }
        }

        private void CardOpenManagementRequested(object sender, EventArgs e)
        {
            ComputerCard card = (ComputerCard)sender;
            if (card.IsManagementBusy)
                return;

            card.SetManagementBusy(true);
            try
            {
                ComputerManagementService.RequestElevatedOpen(card.ComputerName);
            }
            catch (Exception exception)
            {
                string details = exception.Message;
                Win32Exception win32 = exception as Win32Exception;
                if (win32 != null && win32.NativeErrorCode == 1223)
                {
                    details = "Запрос повышения прав был отменён.";
                }
                else if (win32 != null && win32.NativeErrorCode == 1385)
                {
                    details = "Для учётной записи запрещён требуемый тип входа.";
                }

                AuditLogger.Log("Error", "OpenManagement", details);
                MessageBox.Show(
                    this,
                    "Не удалось открыть «Управление компьютером»:\r\n" + details,
                    "Управление ПК",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            finally
            {
                if (!card.IsDisposed)
                    card.SetManagementBusy(false);
            }
        }

        private void CardRemoveRequested(object sender, EventArgs e)
        {
            ComputerCard card = (ComputerCard)sender;
            DialogResult answer = MessageBox.Show(
                this,
                "Удалить «" + card.ComputerName + "» из списка?",
                "ShadowDesk",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (answer != DialogResult.Yes)
                return;

            entries.RemoveAll(item =>
                String.Equals(item.ComputerName, card.ComputerName,
                    StringComparison.OrdinalIgnoreCase));
            cards.Remove(card);
            toolTip.SetToolTip(card,null);
            cardsPanel.Controls.Remove(card);
            card.Dispose();
            PersistEntries();
            UpdateEmptyState();
        }

        private async void RefreshAllButtonClick(object sender, EventArgs e)
        {
            await RefreshAllAsync();
        }

        private async void SettingsButtonClick(object sender, EventArgs e)
        {
            using (SettingsDialog dialog = new SettingsDialog(settings.Copy()))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
            }

            settings = SettingsStore.Load();
            UpdateCredentialStatus();
            await RefreshAllAsync();
        }

        private void UpdateCredentialStatus()
        {
            if (settings.UseAlternateCredentials)
            {
                settingsButton.Text = "⚙  Отдельная учётная запись";
                settingsButton.BackColor = Color.FromArgb(220, 252, 231);
                settingsButton.ForeColor = Color.FromArgb(5, 150, 105);
                toolTip.SetToolTip(settingsButton, "Сетевой вход: " + settings.UserName);
            }
            else
            {
                settingsButton.Text = "⚙ Настройки доступа";
                settingsButton.BackColor = Color.FromArgb(241, 245, 249);
                settingsButton.ForeColor = Color.FromArgb(51, 65, 85);
                toolTip.SetToolTip(settingsButton, "Настроить альтернативную учетную запись");
            }
        }

        private async Task RefreshAllAsync()
        {
            if (refreshing) return;
            refreshing = true;
            refreshAllButton.Text = "Обновление…";
            refreshAllButton.Enabled = false;
            Task<SessionResult>[] tasks = cards
                .Where(card => !card.IsDisposed)
                .Select(RefreshCardAsync)
                .ToArray();

            try
            {
                await Task.WhenAll(tasks);
            }
            finally
            {
                refreshing = false;
                if (!IsDisposed)
                {
                    refreshAllButton.Text = "↻  Обновить";
                    refreshAllButton.Enabled = true;
                }
            }
        }

        private async Task<SessionResult> RefreshCardAsync(ComputerCard card)
        {
            if (card.IsDisposed)
                return null;
            if (card.IsLoading)
                return null;

            card.SetLoading();
            if(selected==card)Pick(card);
            AppSettings querySettings = settings.Copy();
            SessionResult result = await Task.Run(
                () => SessionService.GetActiveSession(
                    card.ComputerName,
                    querySettings));

            if (card.IsDisposed || IsDisposed) return null;
            card.ApplyResult(result);
            toolTip.SetToolTip(card,card.ComputerName+"\n"+card.Address+"\n"+card.Info.Summary+card.Info.Error);
            UpdateEmptyState();

            return result;
        }

        private void PersistEntries()
        {
            try
            {
                ComputerStore.Save(entries);
            }
            catch (Exception exception)
            {
                AuditLogger.Log("Error", "PersistEntries", exception.Message);
                MessageBox.Show(this, "Не удалось сохранить список. Изменения действуют до закрытия окна.\r\n" + exception.Message, "ShadowDesk");
            }
        }

        internal static bool Matches(int filter, int state, string query, string host, string users, string address)
        {
            return (filter == 0 || filter == state) &&
                (host.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 users.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 address.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void UpdateEmptyState()
        {
            string query = searchBox.Text.Trim();
            int[] totals = new int[filters.Length];
            int shown = 0;
            ComputerCard first=null;bool keep=false;
            cardsPanel.SuspendLayout();
            foreach (ComputerCard card in cards)
            {
                totals[0]++;
                if (card.StateIndex > 0) totals[card.StateIndex]++;
                if(card.Entry.Favorite)totals[4]++;
                bool visible = (filter!=4||card.Entry.Favorite)&&Matches(filter==4?0:filter, card.StateIndex, query, card.ComputerName,
                    card.LastUsersSummary, card.Address);
                card.Visible = visible;
                if(visible){
                    shown++;
                    if(first==null||(descending?-1:1)*StringComparer.OrdinalIgnoreCase.Compare(card.ComputerName,first.ComputerName)<0)first=card;
                    if(card==selected)keep=true;
                }
            }
            for (int i = 0; i < tabs.Count; i++)
            {
                tabs[i].Text = new[]{"▣","●","○","!","☆"}[i]+"   "+filters[i]+"    "+totals[i];
                tabs[i].BackColor=filter==i?Color.FromArgb(220,232,255):Palette.Side;
                tabs[i].ForeColor=filter==i?Color.FromArgb(15,76,182):Palette.Ink;
            }
            Pick(keep?selected:first);
            countLabel.Text="Показано "+shown+" из "+cards.Count;
            if (shown == 0)
            {
                emptyLabel.Text = cards.Count == 0 ? "Нажмите «Добавить» в верхней панели" :
                    "Нет совпадений. Нажмите Esc для сброса.";
                if (!cardsPanel.Controls.Contains(emptyLabel)) cardsPanel.Controls.Add(emptyLabel);
            }
            else cardsPanel.Controls.Remove(emptyLabel);
            cardsPanel.ResumeLayout();
        }
    }

    internal sealed class SettingsDialog : Form
    {
        private readonly CheckBox useCredentialsBox;
        private readonly TextBox userNameBox;
        private readonly TextBox passwordBox;
        private readonly CheckBox showPasswordBox;
        private readonly Button saveButton;

        private readonly AppSettings original;

        public SettingsDialog(AppSettings settings)
        {
            original = settings;
            Text = "Настройки сетевого входа — ShadowDesk";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(520, 430);
            BackColor = Color.FromArgb(243, 246, 249);
            Font = new Font("Segoe UI", 9F);

            Panel header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 74,
                BackColor = Color.White
            };
            Label title = new Label
            {
                AutoSize = true,
                Location = new Point(24, 14),
                Font = new Font("Segoe UI Semibold", 14F),
                ForeColor = Color.FromArgb(8, 116, 102),
                Text = "Сетевые учётные данные"
            };
            Label subtitle = new Label
            {
                AutoSize = true,
                Location = new Point(26, 46),
                Font = new Font("Segoe UI", 9F),
                ForeColor = Color.FromArgb(100, 116, 139),
                Text = "Для аутентификации на удаленных узлах вне домена"
            };
            header.Controls.Add(title);
            header.Controls.Add(subtitle);
            Controls.Add(header);

            useCredentialsBox = new CheckBox
            {
                AutoSize = true,
                Location = new Point(28, 96),
                Font = new Font("Segoe UI Semibold", 9.5F),
                ForeColor = Color.FromArgb(51, 65, 85),
                Text = "Использовать отдельную учетную запись",
                Checked = settings != null && settings.UseAlternateCredentials
            };
            useCredentialsBox.CheckedChanged += delegate { UpdateFieldsState(); };
            Controls.Add(useCredentialsBox);

            Label userLabel = new Label
            {
                AutoSize = true,
                Location = new Point(28, 137),
                ForeColor = Color.FromArgb(71, 85, 105),
                Text = "Имя пользователя"
            };
            Controls.Add(userLabel);

            userNameBox = new TextBox
            {
                Location = new Point(28, 159),
                Size = new Size(462, 28),
                Font = new Font("Segoe UI", 10F),
                Text = settings == null ? String.Empty : settings.UserName
            };
            NativeUi.SetCueText(userNameBox, @"DOMAIN\user или user@domain.local");
            Controls.Add(userNameBox);

            Label passwordLabel = new Label
            {
                AutoSize = true,
                Location = new Point(28, 210),
                ForeColor = Color.FromArgb(71, 85, 105),
                Text = "Пароль"
            };
            Controls.Add(passwordLabel);

            passwordBox = new TextBox
            {
                Location = new Point(28, 232),
                Size = new Size(462, 28),
                Font = new Font("Segoe UI", 10F),
                UseSystemPasswordChar = true,
                MaxLength = 256
            };
            Controls.Add(passwordBox);

            if (settings != null && !String.IsNullOrWhiteSpace(settings.ProtectedPassword))
                NativeUi.SetCueText(passwordBox, "Оставьте пустым, чтобы сохранить текущий пароль");
            Controls.Add(new Label {
                Location = new Point(28, 309), Size = new Size(468, 46),
                Text = "Если отключить отдельную учётную запись и сохранить настройки, сохранённый пароль будет удалён.",
                ForeColor = Color.FromArgb(71, 85, 105) });

            showPasswordBox = new CheckBox
            {
                AutoSize = true,
                Location = new Point(310, 272),
                Font = new Font("Segoe UI", 9F),
                ForeColor = Color.FromArgb(100, 116, 139),
                Text = "Показать новый пароль"
            };
            showPasswordBox.CheckedChanged += delegate
            {
                passwordBox.UseSystemPasswordChar = !showPasswordBox.Checked;
            };
            Controls.Add(showPasswordBox);

            Button clearButton = UiFactory.CreateButton(
                "Очистить",
                Color.FromArgb(254, 226, 226),
                Color.FromArgb(185, 28, 28),
                new Size(98, 36));
            clearButton.Location = new Point(28, 362);
            clearButton.Click += ClearButtonClick;
            Controls.Add(clearButton);

            Button cancelButton = UiFactory.CreateButton(
                "Отмена",
                Color.FromArgb(241, 245, 249),
                Color.FromArgb(71, 85, 105),
                new Size(98, 36));
            cancelButton.Location = new Point(270, 362);
            cancelButton.DialogResult = DialogResult.Cancel;
            Controls.Add(cancelButton);

            saveButton = UiFactory.CreateButton(
                "Сохранить",
                Color.FromArgb(8, 116, 102),
                Color.White,
                new Size(110, 36));
            saveButton.Location = new Point(380, 362);
            saveButton.Click += SaveButtonClick;
            Controls.Add(saveButton);

            AcceptButton = saveButton;
            CancelButton = cancelButton;
            UpdateFieldsState();
        }

        private void UpdateFieldsState()
        {
            bool enabled = useCredentialsBox.Checked;
            userNameBox.Enabled = enabled;
            passwordBox.Enabled = enabled;
            showPasswordBox.Enabled = enabled;
        }

        private void SaveButtonClick(object sender, EventArgs e)
        {
            if (useCredentialsBox.Checked)
            {
                if (String.IsNullOrWhiteSpace(userNameBox.Text))
                {
                    MessageBox.Show(this, "Введите имя пользователя.", "ShadowDesk", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }

            try
            {
                SettingsStore.Save(
                    useCredentialsBox.Checked,
                    userNameBox.Text,
                    passwordBox.Text, original);
                passwordBox.Clear();
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, "Не удалось сохранить настройки:\r\n" + exception.Message, "ShadowDesk", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ClearButtonClick(object sender, EventArgs e)
        {
            if (MessageBox.Show(this, "Удалить сохранённые данные входа?", "ShadowDesk",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try { SettingsStore.Save(false, String.Empty, String.Empty); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "ShadowDesk"); return; }
            userNameBox.Clear();
            passwordBox.Clear();
            useCredentialsBox.Checked = false;
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    internal sealed class RowInfo
    {
        public string Name, Address="", Users="", Error="", Time="";
        public int State;
        public int SessionCount;
        public string Summary {get{return SessionCount>1?"Сеансов: "+SessionCount:Users;}}
        public bool Busy;
        public int? Cpu, Ram;
        public string Status { get {return Busy?"Проверка":new[]{"Ожидание","Активен","Свободен","Ошибка"}[State];} }
    }

    internal static class Palette
    {
        internal static readonly Color Ink=Color.FromArgb(26,28,34),Muted=Color.FromArgb(93,98,111),
            Blue=Color.FromArgb(14,101,239),Side=Color.FromArgb(246,246,248),Light=Color.FromArgb(234,236,241);
        public static Font FontOf(int px,bool bold)
        {
            return new Font("Segoe UI",px,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
        }
        public static Button Button(string text,int w,int h)
        {
            Button b=UiFactory.CreateButton(text,Side,Ink,new Size(w,h));
            b.Font=FontOf(14,false);
            b.FlatAppearance.MouseOverBackColor=Color.FromArgb(222,232,248);
            b.FlatAppearance.MouseDownBackColor=Color.FromArgb(197,218,250);
            b.Resize+=delegate {RoundButton(b);};
            RoundButton(b);
            return b;
        }
        static void RoundButton(Button b)
        {
            using(GraphicsPath path=Shape(0,0,b.Width,b.Height,9)) b.Region=new Region(path);
        }
        static GraphicsPath Shape(float x,float y,float w,float h,float r)
        {
            var p=new GraphicsPath();
            float d=Math.Min(Math.Min(w,h),r*2);
            p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);
            p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);
            p.CloseFigure();return p;
        }
        static void Box(Graphics g,Color c,float x,float y,float w,float h,float r)
        {
            if(w<=0||h<=0)return;
            using(var p=Shape(x,y,w,h,r))using(var b=new SolidBrush(c))g.FillPath(b,p);
        }
        static void Text(Graphics g,string s,int x,int y,int w,int h,int px,bool bold,Color color,bool center=false)
        {
            if(w<=0)return;
            using(var f=FontOf(px,bold))using(var b=new SolidBrush(color))
            using(var fmt=new StringFormat {Alignment=center?StringAlignment.Center:StringAlignment.Near,LineAlignment=StringAlignment.Center,
                Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap})
                g.DrawString(s??"",f,b,new RectangleF(x,y,w,h),fmt);
        }
        static void Screen(Graphics g,int x,int y,int w,int state)
        {
            var save=g.Save();g.TranslateTransform(x,y);g.ScaleTransform(w/300f,w/300f);
            Box(g,Light,93,207,114,6,3);
            using(var metal=new LinearGradientBrush(new Rectangle(0,170,1,39),Color.Gray,Color.WhiteSmoke,90f))
                g.FillPolygon(metal,new[]{new Point(131,171),new Point(169,171),new Point(176,207),new Point(124,207)});
            Box(g,Color.Silver,113,205,74,4,2);
            Box(g,Color.FromArgb(194,197,202),0,0,300,177,10);
            Box(g,Color.FromArgb(237,237,239),1,1,298,175,9);
            Color a=state==4?Color.FromArgb(123,181,255):state==3?Color.FromArgb(255,154,166):state==2?Color.FromArgb(255,203,92):state==0?Color.LightSteelBlue:Color.FromArgb(255,166,135);
            using(var bg=new LinearGradientBrush(new Rectangle(6,7,288,147),a,Color.FromArgb(255,246,220),42f))
                g.FillRectangle(bg,6,7,288,147);
            using(var wave=new GraphicsPath()){
                wave.AddBezier(6,137,135,125,133,17,294,19);
                wave.AddLine(294,19,294,154);wave.AddLine(294,154,6,154);wave.CloseFigure();
                using(var brush=new LinearGradientBrush(new Rectangle(6,19,288,135),Color.FromArgb(255,245,233),a,78f))g.FillPath(brush,wave);
                using(var pen=new Pen(Color.White,1))g.DrawBezier(pen,6,137,135,125,133,17,294,19);
            }
            using(var pen=new Pen(Color.FromArgb(200,255,255,255),1.2f))g.DrawBezier(pen,6,112,150,146,209,59,294,56);
            g.FillEllipse(Brushes.DimGray,148,2,4,4);
            g.Restore(save);
        }
        static void Badge(Graphics g,RowInfo d,int x,int y)
        {
            int k=d.Busy?0:d.State;
            Color fg=new[]{Muted,Color.FromArgb(16,123,52),Color.FromArgb(154,93,0),Color.FromArgb(190,36,51)}[k];
            Box(g,new[]{Light,Color.FromArgb(225,249,231),Color.FromArgb(255,243,210),Color.FromArgb(255,229,232)}[k],x,y,98,26,13);
            Box(g,fg,x+9,y+9,8,8,4);
            Text(g,d.Status,x+20,y,77,26,13,false,fg,true);
        }
        public static void Row(Graphics g,int w,RowInfo d,bool chosen,bool hover)
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            if(chosen||hover)Box(g,chosen?Blue:Side,0,1,w,72,10);
            else g.DrawLine(Pens.Gainsboro,12,74,w-12,74);
            Screen(g,12,22,41,d.State==1&&d.Name.Length>0&&d.Name[d.Name.Length-1]%2==0?4:d.State);
            bool ip=w>=405;
            int space=w-(ip?291:176);
            Text(g,d.Name,62,11,space,25,16,true,chosen?Color.White:Ink);
            Text(g,d.Summary.Length>0?d.Summary:ip?d.Status:d.Address.Length>0?d.Address:d.Status,62,36,space,24,14,false,chosen?Color.White:Muted);
            if(ip)Text(g,d.Address,w-226,23,111,27,13,false,chosen?Color.White:Muted,true);
            Badge(g,d,w-108,24);
        }
        static void Meter(Graphics g,int x,int y,int width,string name,int? value,Color color)
        {
            Box(g,Light,x,y,width,76,12);Box(g,Side,x+1,y+1,width-2,74,11);
            Text(g,name,x+12,y+9,width-74,26,14,false,Ink);
            Text(g,value.HasValue?value+"%":"—",x+width-62,y+9,55,26,15,true,Ink,true);
            Box(g,Light,x+14,y+48,width-28,8,4);
            Box(g,color,x+14,y+48,(width-28)*Math.Min(100,Math.Max(0,value.GetValueOrDefault()))/100f,8,4);
        }
        public static void Detail(Graphics g,int w,int h,RowInfo d)
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.DrawLine(Pens.Gainsboro,0,0,0,h);
            int sw=Math.Max(78,Math.Min(Math.Min(w-130,360),(h-368)*100/71));
            int top=Math.Max(12,(h-352-sw*71/100)/2);
            Screen(g,(w-sw)/2,top,sw,d==null?0:d.State);
            int y=top+sw*71/100+10;
            if(d==null){Text(g,"Выберите компьютер",0,y+15,w,42,19,true,Muted,true);return;}
            Badge(g,d,w/2-49,y);
            Text(g,d.Name,14,y+31,w-28,44,d.Name.Length>20?20:28,true,Ink,true);
            Text(g,d.Summary.Length>0?d.Summary:d.Error,14,y+75,w-28,30,15,false,Ink,true);
            Text(g,(d.Address.Length>0?"IP  "+d.Address+"     ":"")+(d.Time.Length>0?"Обновлено "+d.Time:""),8,y+109,w-16,26,13,false,Muted,true);
            int mw=Math.Min(220,(w-54)/2);
            Meter(g,w/2-mw-6,y+150,mw,"ЦП",d.Cpu,Blue);
            Meter(g,w/2+6,y+150,mw,"Память",d.Ram,Color.FromArgb(49,184,96));
        }
    }

    internal sealed class ComputerCard : Button
    {
        public readonly ComputerEntry Entry;
        public readonly RowInfo Info;
        public List<ActiveSessionInfo> Sessions=new List<ActiveSessionInfo>();
        public bool Chosen;
        public string ComputerName {get{return Info.Name;}}
        public string LastUsersSummary {get{return Info.Users;}}
        public string Address {get{return Info.Address;}}
        public int StateIndex {get{return Info.State;}}
        public bool IsLoading {get{return Info.Busy;}}
        public bool IsDriveBusy {get;private set;}
        public bool IsManagementBusy {get;private set;}
        public ComputerCard(ComputerEntry entry)
        {
            Entry=entry;Info=new RowInfo{Name=entry.ComputerName};
            AccessibleName=ComputerName;
            Size=new Size(340,76);Margin=new Padding(0,1,0,1);
            BackColor=Color.White;Cursor=Cursors.Hand;DoubleBuffered=true;
            SetStyle(ControlStyles.ResizeRedraw,true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.White);
            Palette.Row(e.Graphics,Width,Info,Chosen,ClientRectangle.Contains(PointToClient(MousePosition)));
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(e.Graphics,new Rectangle(4,4,Width-8,Height-9));
        }
        public void SetDriveBusy(bool b){IsDriveBusy=b;}
        public void SetManagementBusy(bool b){IsManagementBusy=b;}
        public void SetLoading(){Info.Busy=true;Invalidate();}
        public void ApplyResult(SessionResult r)
        {
            Info.Busy=false;
            Info.State=r.IsAvailable&&r.ActiveSessions!=null&&r.ActiveSessions.Count>0?1:r.NoSessions?2:3;
            Info.Address=r.IpAddress??"";
            Sessions=r.ActiveSessions??new List<ActiveSessionInfo>();
            Info.SessionCount=Info.State==1?r.ActiveSessions.Count:0;
            Info.Users=Info.State==1?String.Join(", ",r.ActiveSessions.Select(s=>s.UserName)):"";
            Info.Error=r.Error??"";
            Info.Cpu=r.CpuUsage;Info.Ram=r.RamUsage;Info.Time=DateTime.Now.ToString("HH:mm:ss");
            AccessibleName=Info.Name+" "+Info.Status+" "+Info.Users;
            Invalidate();
        }
        public static IEnumerable<ActiveSessionInfo> FilterSessions(IEnumerable<ActiveSessionInfo> items,string query)
        {
            query=query.Trim();
            return items.Where(x=>x.UserName.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 ||
                x.SessionId.ToString().Contains(query));
        }

        public void ChooseSession(List<ActiveSessionInfo> sessions,string action,Action<ActiveSessionInfo> onSelected)
        {
            Rectangle area=Screen.FromControl(this).WorkingArea;
            using(Form f=new Form {Text=ComputerName+"  /  Сеансы", BackColor=Color.White,
                StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,ShowInTaskbar=false,
                Size=new Size(Math.Min(610,area.Width-24),Math.Min(580,area.Height-32)),
                MinimumSize=new Size(390,300),Font=Palette.FontOf(14,false)}){
                Panel head=new Panel {Dock=DockStyle.Top,Height=62};
                TextBox search=new TextBox {Location=new Point(16,18),Width=f.ClientSize.Width-32,
                    AccessibleName="Поиск по пользователю или ID"};
                head.Controls.Add(search);
                head.Resize+=delegate {search.Width=Math.Max(100,head.Width-32);};
                NativeUi.SetCueText(search,"Поиск по пользователю или ID сеанса");
                Panel foot=new Panel {Dock=DockStyle.Bottom,Height=65};
                Button ok=Palette.Button(action,144,36),cancel=Palette.Button("Отмена",90,36);
                ok.BackColor=Palette.Blue;ok.ForeColor=Color.White;
                ok.FlatAppearance.MouseOverBackColor=Color.RoyalBlue;
                ok.DialogResult=DialogResult.OK;cancel.DialogResult=DialogResult.Cancel;
                Label count=new Label {Location=new Point(14,22),AutoSize=true};
                foot.Controls.AddRange(new Control[]{ok,cancel,count});
                foot.Resize+=delegate {ok.Location=new Point(foot.Width-160,14);cancel.Location=new Point(foot.Width-(action=="Готово"?106:260),14);};
                ListView view=new ListView {Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,
                    HideSelection=false,Scrollable=true,HeaderStyle=ColumnHeaderStyle.Nonclickable,BorderStyle=BorderStyle.FixedSingle};
                view.Columns.Add("ID",70);view.Columns.Add("Пользователь",300);view.Columns.Add("Станция",130);
                view.Resize+=delegate {view.Columns[1].Width=Math.Max(165,view.ClientSize.Width-225);};
                Action fill=delegate {
                    view.BeginUpdate();view.Items.Clear();
                    foreach(var s in FilterSessions(sessions,search.Text))
                        view.Items.Add(new ListViewItem(new[]{s.SessionId.ToString(),s.UserName,s.StationName??""}){Tag=s});
                    view.EndUpdate();
                    count.Text=view.Items.Count+" из "+sessions.Count;
                    ok.Enabled=false;
                    if(view.Items.Count==1)view.Items[0].Selected=true;
                };
                if(action=="Готово"){cancel.Text="Закрыть";ok.Visible=false;f.AcceptButton=cancel;}
                view.SelectedIndexChanged+=delegate {ok.Enabled=view.SelectedItems.Count==1;};
                search.TextChanged+=delegate {fill();};
                search.KeyDown+=delegate(object src,KeyEventArgs e){
                    if(e.KeyCode==Keys.Down&&view.Items.Count>0){view.Focus();view.Items[0].Selected=true;view.Items[0].Focused=true;e.SuppressKeyPress=true;}
                };
                view.DoubleClick+=delegate {if(ok.Enabled)ok.PerformClick();};
                f.Controls.Add(view);f.Controls.Add(head);f.Controls.Add(foot);
                f.AcceptButton=action=="Готово"?cancel:ok;f.CancelButton=cancel;
                f.Shown+=delegate {fill();search.Focus();};
                if(f.ShowDialog(FindForm())==DialogResult.OK&&view.SelectedItems.Count==1&&!IsDisposed&&Chosen)
                    onSelected((ActiveSessionInfo)view.SelectedItems[0].Tag);
            }
        }
    }

    internal sealed class BrandHeaderPanel : Panel
    {
        public BrandHeaderPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }
    }

    internal sealed class CompanyMark : Control
    {
        public CompanyMark()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }
    }

    internal static class UiFactory
    {
        public static Button CreateButton(
            string text,
            Color backColor,
            Color foreColor,
            Size size)
        {
            return new Button
            {
                Text = text,
                Size = size,
                BackColor = backColor,
                ForeColor = foreColor,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                Font = new Font("Segoe UI Semibold", 9F),
                UseVisualStyleBackColor = false,
                FlatAppearance =
                {
                    BorderSize = 0,
                    MouseOverBackColor = ControlPaint.Light(backColor, 0.05F),
                    MouseDownBackColor = ControlPaint.Dark(backColor, 0.05F)
                }
            };
        }
    }

    internal static class NativeUi
    {
        private const int EmSetCueBanner = 0x1501;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(
            IntPtr window,
            int message,
            IntPtr parameter,
            string text);

        public static void SetCueText(TextBox textBox, string text)
        {
            SendMessage(textBox.Handle, EmSetCueBanner, IntPtr.Zero, text);
        }
    }
}