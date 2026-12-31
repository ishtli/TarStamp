using System;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("TarStamp")]
[assembly: AssemblyDescription("本地文件夹打包与校验")]
[assembly: AssemblyProduct("TarStamp")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace TarStamp
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            if (args.Length == 0 || (args.Length == 1 && (Directory.Exists(args[0]) || File.Exists(args[0]))))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainWindow(args.Length == 0 ? null : args[0]));
                return 0;
            }
            try
            {
                Archive task = new Archive(CancellationToken.None, null);
                Archive.Result result;
                if ((args.Length == 2 || (args.Length == 3 && args[2] == "--fast")) && args[0] == "pack")
                    result = task.Pack(args[1], args.Length == 2, DateTime.Now);
                else if (args.Length == 2 && args[0] == "verify")
                    result = task.Verify(args[1]);
                else
                {
                    Console.Error.WriteLine("TarStamp.exe pack <folder> [--fast] | verify <archive.tar>");
                    return 2;
                }
                Console.WriteLine(result.Path);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }
    }
}
