using System.IO;

namespace Hotline
{
    internal static class AppBranding
    {
        private static readonly string folder = Path.Combine(Path.GetDirectoryName(typeof(AppBranding).Assembly.Location), "Assets");
        public static void Apply(object definition, string id)
        {
            bool zoinbase = File.Exists(Path.Combine(folder, id + ".png"));
            string path = Path.Combine(folder, id + (zoinbase ? ".png" : ".svg"));
            if (!File.Exists(path)) return;
            Native.Set(definition, "iconResource", null);
            Native.Set(definition, "iconPath", zoinbase ? path : null);
            Native.Set(definition, "iconSvg", zoinbase ? null : path);
        }
    }
}
