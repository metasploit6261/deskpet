// 程序入口：创建 WPF Application 并显示桌宠窗口。
// 原代码只有 DeskPetWindow，没有 Main；这里补一个最小入口。
// 另支持离线渲染一张预览图：  SEU_Token_Guard.exe --shot out.png [panel] [progress]

using System;
using System.Windows;

namespace DeskPet
{
    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Length >= 2 && args[0] == "--shot")
            {
                bool panel = args.Length > 2 && args[2] == "panel";
                string progress = args.Length > 3 ? args[3] : "thinking";
                var shot = new DeskPetWindow();
                shot.RenderPreview(args[1], 42, 61, 82, progress, panel);
                return;
            }

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var window = new DeskPetWindow();
            app.Run(window);
        }
    }
}
