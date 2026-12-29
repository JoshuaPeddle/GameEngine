using Avalonia.Media.Imaging;
using System.Threading.Tasks;

namespace GameEngine.Editor.Models
{
    public class Texture
    {
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;

        /// <summary>When the picture was last written, to tell a new one with the same name.</summary>
        public System.DateTime Written { get; init; }

        /// <summary>Null until an image has been loaded for this entry.</summary>
        public Task<Bitmap>? Bitmap { get; set; }

        public Texture(string name, string path, Task<Bitmap> bitmap)
        {
            Name = name;
            Path = path;
            Bitmap = bitmap;
        }

        public Texture()
        {
        }
    }
}
