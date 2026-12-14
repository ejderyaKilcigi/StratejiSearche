namespace StratejiSearche;

/// <summary>Ayar dosyası yardımcıları.</summary>
internal static class SettingsFile
{
    /// <summary>
    /// Dosyayı önce geçici bir dosyaya yazar, sonra tek adımda yerine koyar. Yazma yarıda kesilirse (elektrik, çökme)
    /// eski dosya bozulmadan kalır; anahtarlar ve güvenlik sınırları yarım yazılmış bir dosya yüzünden kaybolmaz.
    /// </summary>
    public static void WriteAllTextAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}
