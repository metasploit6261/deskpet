// 程序入口：创建 WPF Application 并显示桌宠窗口。
// 原代码只有 DeskPetWindow，没有 Main；这里补一个最小入口。
// 另支持：
//   SEU_Token_Guard.exe --shot out.png [panel] [progress]   离线渲染一张预览图
//   SEU_Token_Guard.exe --state out.txt                     打印一次实时状态读取结果
//   SEU_Token_Guard.exe --clip out.png <name> [frame]        离线渲染一帧 Clawd 播片

using System;
using System.IO;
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

            if (args.Length >= 3 && args[0] == "--clip")
            {
                int frame = 0;
                if (args.Length > 3) int.TryParse(args[3], out frame);
                var clipWin = new DeskPetWindow();
                clipWin.RenderClipPreview(args[1], args[2], frame);
                return;
            }

            if (args.Length >= 2 && args[0] == "--state")
            {
                PetState.SetBaseDirectory(AppContext.BaseDirectory);
                var st = new PetState();
                st.Update(1.0, "");
                st.Update(1.0, "");
                File.WriteAllText(args[1], string.Format(
                    "source={0}\nlive={1}\nprogress={2}\nerror={3}\ntokens={4}\nquota={5:F0}\n",
                    st.Source, st.FileLive, st.Progress, st.AgentError, st.Tokens, st.Quota));
                return;
            }

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var window = new DeskPetWindow();
            app.Run(window);
        }
    }
}
