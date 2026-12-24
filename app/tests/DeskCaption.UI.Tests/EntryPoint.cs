using System;
using System.Linq;
using System.Runtime.InteropServices;

namespace DeskCaption.Tests
{
    /// What xunit would generate, with an end of its own: when a program that has watched many others ends, the clean-up of Windows'
    /// UI Automation library can run for ever. The results are written by then.
    static class EntryPoint
    {
        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        static extern bool TerminateProcess(IntPtr process, int code);

        static int Main(string[] args)
        {
            int code = args.Any(a => a == "-automated" || a == "@@") // from a development environment
                ? Xunit.Runner.InProc.SystemConsole.ConsoleRunner.Run(args).GetAwaiter().GetResult()
                : Xunit
                    .MicrosoftTestingPlatform.TestPlatformTestFramework.RunAsync(args, SelfRegisteredExtensions.AddSelfRegisteredExtensions)
                    .GetAwaiter()
                    .GetResult();
            RunningApp.DeleteProgram();
            Console.Out.Flush();
            Console.Error.Flush();
            TerminateProcess(GetCurrentProcess(), code);
            return code;
        }
    }
}
