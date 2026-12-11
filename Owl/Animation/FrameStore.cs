using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EnchantedDesktop.Owl.Animation
{
    /// <summary>帧图缓存：帧名 → 程序资源里的 PNG（owl_{帧名}.png）。</summary>
    public static class FrameStore
    {
        private static readonly Dictionary<string, ImageSource> Cache = new();

        public static ImageSource Get(string frame)
        {
            if (Cache.TryGetValue(frame, out var src)) return src;
            var uri = new Uri($"pack://application:,,,/Assets/Owls/Owl01/owl_{frame}.png");
            var bf = BitmapFrame.Create(uri);
            Cache[frame] = bf;
            return bf;
        }
    }
}
