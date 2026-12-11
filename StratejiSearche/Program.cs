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
            // To customize application configuration such as set high DPI settings or default font,
            // see https://aka.ms/applicationconfiguration.
            ApplicationConfiguration.Initialize();
            Theme.Load();
            // Uygulama Piyasa Takibi ile açılır; Strateji Laboratuvarı oradaki düğmeyle açılır
            Application.Run(new MarketWatchForm());
        }
    }
}