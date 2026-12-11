using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

[assembly: AssemblyTitle("近传")]
[assembly: AssemblyProduct("近传")]
[assembly: AssemblyDescription("手机和电脑之间的安全对话与文件互传工具")]
[assembly: AssemblyVersion("2.2.0.0")]

internal static class Launcher
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr AddDllDirectory(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private delegate void SetPythonPath(string path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int PythonMain(int count, IntPtr args);

    internal static string ResolveAppDir()
    {
        string explicitDir = Environment.GetEnvironmentVariable("JINCHUAN_APP_DIR");
        if (!String.IsNullOrEmpty(explicitDir))
            return Path.GetFullPath(explicitDir);
        string exe = Assembly.GetExecutingAssembly().Location;
        return Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory;
    }

    internal static string ResolveDataDir()
    {
        string explicitDir = Environment.GetEnvironmentVariable("JINCHUAN_DATA_DIR");
        if (!String.IsNullOrEmpty(explicitDir))
            return Path.GetFullPath(explicitDir);
        string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!String.IsNullOrEmpty(local) && !local.StartsWith("C:\\Users\\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(local, "JinChuan");
        string appDir = ResolveAppDir();
        if (appDir.StartsWith("D:\\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(appDir, "Data");
        if (Directory.Exists("D:\\"))
            return @"D:\JinChuan\Data";
        if (String.IsNullOrEmpty(local))
            local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "JinChuan");
    }

    internal static string DataDirHash(string dataDir)
    {
        using (SHA256 sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(dataDir.ToLowerInvariant()));
            return BitConverter.ToString(hash).Replace("-", "").Substring(0, 24);
        }
    }

    private static string ExtractApplication(string dataDir)
    {
        string parent = Path.Combine(dataDir, "Runtime");
        Directory.CreateDirectory(parent);
        using (Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.zip"))
        using (SHA256 sha = SHA256.Create())
        {
            string version = BitConverter.ToString(sha.ComputeHash(payload)).Replace("-", "").Substring(0, 32);
            string target = Path.Combine(parent, version);
            if (!Directory.Exists(target))
            {
                string temp = Path.Combine(parent, "stage-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temp);
                try
                {
                    payload.Position = 0;
                    using (var archive = new ZipArchive(payload, ZipArchiveMode.Read, true))
                        archive.ExtractToDirectory(temp);
                    try { Directory.Move(temp, target); }
                    catch (IOException) { if (!Directory.Exists(target)) throw; }
                }
                finally
                {
                    if (Directory.Exists(temp))
                        try { Directory.Delete(temp, true); } catch { }
                }
            }
            // Best-effort cleanup of stale runtime versions so disk usage stays tidy.
            try
            {
                foreach (string sibling in Directory.GetDirectories(parent))
                {
                    string name = Path.GetFileName(sibling);
                    if (!String.Equals(name, version, StringComparison.OrdinalIgnoreCase) &&
                        !name.StartsWith("stage-", StringComparison.OrdinalIgnoreCase))
                    {
                        try { Directory.Delete(sibling, true); } catch { }
                    }
                }
            }
            catch { }
            return target;
        }
    }

    private static int RunApplication(string directory, string[] args)
    {
        AddDllDirectory(directory);
        IntPtr module = LoadLibraryEx(Path.Combine(directory, "python314.dll"), IntPtr.Zero, 0x1100);
        if (module == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var setPath = (SetPythonPath)Marshal.GetDelegateForFunctionPointer(
            GetProcAddress(module, "Py_SetPath"), typeof(SetPythonPath));
        var run = (PythonMain)Marshal.GetDelegateForFunctionPointer(
            GetProcAddress(module, "Py_Main"), typeof(PythonMain));
        string app = Path.Combine(directory, "app");
        setPath(String.Join(";", new[] { Path.Combine(directory, "python314.zip"), directory, app }));
        string[] flags = { Assembly.GetExecutingAssembly().Location, "-I", "-S", "-B", "-u", Path.Combine(app, "main.py") };
        string[] command = new string[flags.Length + args.Length];
        flags.CopyTo(command, 0);
        args.CopyTo(command, flags.Length);
        IntPtr arguments = Marshal.AllocHGlobal(IntPtr.Size * (command.Length + 1));
        IntPtr[] values = new IntPtr[command.Length];
        try
        {
            for (int i = 0; i < command.Length; i++)
            {
                values[i] = Marshal.StringToHGlobalUni(command[i]);
                Marshal.WriteIntPtr(arguments, i * IntPtr.Size, values[i]);
            }
            Marshal.WriteIntPtr(arguments, command.Length * IntPtr.Size, IntPtr.Zero);
            return run(command.Length, arguments);
        }
        finally
        {
            foreach (IntPtr value in values)
                if (value != IntPtr.Zero) Marshal.FreeHGlobal(value);
            Marshal.FreeHGlobal(arguments);
        }
    }

    private sealed class JinChuanAppContext : System.Windows.Forms.ApplicationContext
    {
        readonly SplashForm splash;
        readonly string dataDir;
        readonly EventWaitHandle wakeEvent;

        public JinChuanAppContext(string dataDir, EventWaitHandle wakeEvent)
        {
            this.dataDir = dataDir;
            this.wakeEvent = wakeEvent;
            splash = new SplashForm();
            splash.Shown += async (s, e) => await BootAsync();
            splash.Show();
        }

        async System.Threading.Tasks.Task BootAsync()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                splash.SetProgress("正在准备运行环境…", 0.25);
                string directory = await System.Threading.Tasks.Task.Run(() => ExtractApplication(dataDir));
                splash.SetProgress("正在启动本地加密服务…", 0.48);
                var server = new Thread(() =>
                {
                    try { RunApplication(directory, new[] { "--no-browser", "--native" }); }
                    catch (Exception error) { System.Windows.Forms.MessageBox.Show(error.Message, "近传启动失败"); }
                });
                server.IsBackground = true;
                server.Start();

                var client = new DesktopClient();
                client.AttachWakeEvent(wakeEvent);
                client.OnStartupProgress = (stage, pct) => splash.SetProgress(stage, pct);
                await client.PrepareBeforeShowAsync();

                // Hold briefly so the Apple launch transition looks calm and smooth rather than flickering.
                long remaining = 600 - sw.ElapsedMilliseconds;
                if (remaining > 0) await System.Threading.Tasks.Task.Delay((int)remaining);

                client.Opacity = 0.0;
                client.FormClosed += (s, e) => ExitThread();
                MainForm = client;
                client.Show();
                client.Activate();

                var fadeOut = splash.FadeOutAndCloseAsync();
                for (int i = 1; i <= 10 && !client.IsDisposed; i++)
                {
                    client.Opacity = i / 10.0;
                    await System.Threading.Tasks.Task.Delay(15);
                }
                if (!client.IsDisposed) client.Opacity = 1.0;
                await fadeOut;
            }
            catch (Exception error)
            {
                try { if (!splash.IsDisposed) { splash.Close(); splash.Dispose(); } } catch { }
                System.Windows.Forms.MessageBox.Show(error.Message, "近传启动失败");
                ExitThread();
            }
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            string appDir = ResolveAppDir();
            string dataDir = ResolveDataDir();
            Directory.CreateDirectory(dataDir);
            Environment.SetEnvironmentVariable("JINCHUAN_APP_DIR", appDir);
            Environment.SetEnvironmentVariable("JINCHUAN_DATA_DIR", dataDir);

            if (Array.IndexOf(args, "--no-browser") >= 0)
            {
                string directory = ExtractApplication(dataDir);
                return RunApplication(directory, args);
            }

            string hash = DataDirHash(dataDir);
            bool createdNew;
            using (var uiMutex = new Mutex(true, "Local\\JinChuan-UI-" + hash, out createdNew))
            {
                string wakeName = "Local\\JinChuan-Show-" + hash;
                if (!createdNew)
                {
                    try
                    {
                        using (var wake = EventWaitHandle.OpenExisting(wakeName))
                            wake.Set();
                    }
                    catch { }
                    return 0;
                }
                using (var wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, wakeName))
                {
                    System.Windows.Forms.Application.EnableVisualStyles();
                    System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
                    System.Windows.Forms.Application.Run(new JinChuanAppContext(dataDir, wakeEvent));
                    return 0;
                }
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("近传启动失败：" + error.Message);
            if (!Console.IsInputRedirected)
            {
                Console.Error.WriteLine("按回车键关闭窗口。");
                Console.ReadLine();
            }
            return 1;
        }
    }
}
