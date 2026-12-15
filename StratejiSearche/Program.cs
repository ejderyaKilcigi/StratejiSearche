namespace StratejiSearche
{
    internal static class Program
    {
        /// <summary>
        ///  The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main()
        {
            // Velopack kurulum/güncelleme kancaları; en başta çalışmalı
            Velopack.VelopackApp.Build().Run();

            // To customize application configuration such as set high DPI settings or default font,
            // see https://aka.ms/applicationconfiguration.
            ApplicationConfiguration.Initialize();
            Theme.Load();
            SetDefaultFormIcon();
            // Kurulu sürümde açılışta yeni sürüm var mı bak; varsa sor ve güncelle
            UpdateService.CheckAtStartup();
            // Pine Script göstergeleri klasörüne örnek gösterge (bir kez)
            Core.PineLibrary.EnsureSample();
            // Uygulama Piyasa Takibi ile açılır; Strateji Laboratuvarı oradaki düğmeyle açılır
            Application.Run(new MarketWatchForm());
        }

        /// <summary>Tüm pencerelerin (diyaloglar dahil) varsayılan simgesini uygulama simgesi yapar.</summary>
        static void SetDefaultFormIcon()
        {
            try
            {
                using var stream = typeof(Program).Assembly.GetManifestResourceStream("StratejiSearche.app.ico");
                if (stream is null) return;
                var icon = new Icon(stream);
                var field = typeof(Form).GetField("s_defaultIcon",
                                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                            ?? typeof(Form).GetField("defaultIcon",
                                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                field?.SetValue(null, icon);
            }
            catch { /* simge yüklenemezse varsayılan simgeyle devam */ }
        }
    }
}