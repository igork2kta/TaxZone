using Microsoft.Playwright;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace TaxZone.Services
{
    internal static class TaxBrowserWindow
    {
        public static async Task SetVisibleAsync(IBrowser browser, bool visible)
        {
            var session = await browser.NewBrowserCDPSessionAsync();
            int processId;
            try
            {
                var result = await session.SendAsync("SystemInfo.getProcessInfo");
                if (result == null)
                    throw new InvalidOperationException("Não foi possível identificar o processo do navegador do Tax.");

                processId = result.Value.GetProperty("processInfo")
                    .EnumerateArray()
                    .Single(process => process.GetProperty("type").GetString() == "browser")
                    .GetProperty("id").GetInt32();
            }
            finally
            {
                await session.DetachAsync();
            }

            var windows = new List<nint>();
            int? windowError = null;
            if (!EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out uint windowProcessId);
                if (windowProcessId == processId)
                {
                    var className = new StringBuilder(256);
                    if (GetClassName(window, className, className.Capacity) == 0)
                    {
                        windowError = Marshal.GetLastWin32Error();
                        return false;
                    }

                    if (className.ToString() == "Chrome_WidgetWin_1")
                        windows.Add(window);
                }
                return true;
            }, nint.Zero))
                throw new Win32Exception(windowError ?? Marshal.GetLastWin32Error());

            if (windows.Count == 0)
                throw new InvalidOperationException("A janela do navegador do Tax não foi encontrada.");

            foreach (nint window in windows)
            {
                // ShowWindow returns the previous visibility, not whether the operation succeeded.
                ShowWindow(window, visible ? 9 : 0);
                if (IsWindowVisible(window) != visible)
                    throw new InvalidOperationException(visible
                        ? "Não foi possível exibir o navegador do Tax."
                        : "Não foi possível ocultar o navegador do Tax.");
            }
        }

        private delegate bool EnumWindowsCallback(nint window, nint parameter);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetClassName(nint window, StringBuilder className, int maxCount);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(nint window, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(nint window);
    }
}
