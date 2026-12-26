using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Kubo.Native;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Kubo
{
    public static class Program
    {
        public const string MutexName = "Kubo_TaskbarLauncher_SingleInstance";
        public const string PipeName = "Kubo_TaskbarLauncher_Pipe";

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [DllImport("user32.dll")]
        private static extern void PostQuitMessage(int nExitCode);

        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [STAThread]
        public static void Main(string[] args)
        {
            NativeMethods.GetCursorPos(out var clickPt);

            bool isExit = args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase));
            bool isSilent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
            string requestedGroup = ParseGroupArg(args);

            using var mutex = new Mutex(true, MutexName, out bool isFirstInstance);
            if (!isFirstInstance)
            {
                // Drain the message queue briefly to clear the Windows cursor busy state.
                PostQuitMessage(0);
                GetMessage(out _, IntPtr.Zero, 0, 0);

                if (isExit)
                {
                    SendCommand("EXIT");
                }
                else if (!isSilent)
                {
                    string cmd = !string.IsNullOrWhiteSpace(requestedGroup)
                        ? $"GROUP:{requestedGroup}|{clickPt.X}|{clickPt.Y}"
                        : "STUDIO";
                    SendCommand(cmd);
                }
                return;
            }

            if (isExit)
            {
                return;
            }

            var app = new App(requestedGroup, isSilent, clickPt.X, clickPt.Y);
            app.InitializeComponent();
            app.Run();
        }

        private static string ParseGroupArg(string[] args)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i].Equals("--group", StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }
            return string.Empty;
        }

        private static void SendCommand(string command)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                client.Connect(300);
                using var writer = new StreamWriter(client) { AutoFlush = true };
                writer.WriteLine(command);
            }
            catch
            {
            }
        }
    }
}
