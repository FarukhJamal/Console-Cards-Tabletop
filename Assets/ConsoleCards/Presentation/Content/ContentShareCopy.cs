using System;
using System.IO;
using ConsoleCards.Presentation.Art;
using UnityEngine;

namespace ConsoleCards.Presentation.Content
{
    /// <summary>
    /// SHARE-COPY (owner, 2026-11-27): the picture a host sends to a room is a smaller "share copy" of its own: a
    /// high-quality JPG when every pixel is fully opaque, else the original PNG; its size is rounded down to a
    /// multiple of 4 (cropping at most 3 pixels from the right and bottom) so the guest can compress it for the
    /// graphics card. The copy is made once and kept next to the original as "&lt;file&gt;.share" in the host's own
    /// profile (never in the room's memory), made again only when the original is newer. Main thread only.
    /// SHARE-SMALL (owner, 2026-12-22): a copy is at most 1024 pixels on its longest side, and a picture with
    /// see-through parts goes as a JPG plus a small grey PNG of its alpha (<see cref="ArtLibrary.PackShareCopy"/>).
    /// </summary>
    public static class ContentShareCopy
    {
        public const string Suffix = ".share";
        private const int JpgQuality = 90;
        private const int MaxSide = 1024; // SHARE-SMALL

        public static bool IsPicture(string path)
        {
            string extension = Path.GetExtension(path ?? string.Empty).ToLowerInvariant();
            return extension == ".png" || extension == ".jpg" || extension == ".jpeg";
        }

        public static bool IsShareFile(string path) =>
            path != null && path.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The file to send for a picture: its share copy (made now when it is missing or older than the picture), or
        /// the picture itself when no copy can be made. Pictures held for a room are already share copies.
        /// </summary>
        public static string Prepare(string picturePath)
        {
            if (!IsPicture(picturePath) || ContentIO.IsRoomPath(picturePath)) return picturePath;
            string share = picturePath + Suffix;
            try
            {
                if (File.Exists(share) && File.GetLastWriteTimeUtc(share) > File.GetLastWriteTimeUtc(picturePath) && !IsOldCopy(share)) return share;
                byte[] made = Make(File.ReadAllBytes(picturePath));
                if (made == null) return picturePath;
                File.WriteAllBytes(share, made);
                return share;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Content] A smaller copy of a picture to share could not be made: {exception.Message}");
                return picturePath;
            }
        }

        /// <summary>
        /// A picture was just stored in the host's own profile: its old share copy goes and the new one is made now, so it
        /// is ready before a room starts. The picture's time is set to now, because a copied file keeps the time of the
        /// file it came from, which could be older than the share copy it replaces.
        /// </summary>
        public static void AfterStore(string storedPath, bool makeCopy)
        {
            try
            {
                File.SetLastWriteTimeUtc(storedPath, DateTime.UtcNow);
                Delete(storedPath);
                if (makeCopy) Prepare(storedPath);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Content] A smaller copy of a picture to share could not be made: {exception.Message}");
            }
        }

        /// <summary>The picture's share copy goes (the picture was deleted or replaced).</summary>
        public static void Delete(string picturePath)
        {
            try
            {
                string share = picturePath + Suffix;
                if (File.Exists(share)) File.Delete(share);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Content] A smaller copy of a picture could not be removed: {exception.Message}");
            }
        }

        // The bytes to send for a picture; null when the bytes are not a picture.
        private static byte[] Make(byte[] original)
        {
            Texture2D picture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!picture.LoadImage(original, false)) return null;
                int width = picture.width;
                int height = picture.height;
                int newWidth = width >= 4 ? width - (width % 4) : width;
                int newHeight = height >= 4 ? height - (height % 4) : height;
                int longest = Math.Max(width, height);
                bool smaller = longest > MaxSide;
                if (smaller)
                {
                    double scale = (double)MaxSide / longest;
                    newWidth = Math.Max(4, (int)(width * scale) / 4 * 4);
                    newHeight = Math.Max(4, (int)(height * scale) / 4 * 4);
                }

                bool crop = !smaller && (newWidth != width || newHeight != height);
                Color32[] all = picture.GetPixels32();
                Color32[] pixels = all;
                if (smaller)
                {
                    pixels = Shrink(all, width, height, newWidth, newHeight);
                }
                else if (crop)
                {
                    // Rows run from the bottom up: dropping the bottom rows is dropping rows from the start.
                    pixels = new Color32[newWidth * newHeight];
                    int firstRow = height - newHeight;
                    for (int row = 0; row < newHeight; row++)
                        Array.Copy(all, (firstRow + row) * width, pixels, row * newWidth, newWidth);
                }

                bool opaque = true;
                for (int i = 0; i < pixels.Length && opaque; i++) opaque = pixels[i].a == 255;
                Texture2D shaped = picture;
                try
                {
                    if (smaller || crop)
                    {
                        shaped = new Texture2D(newWidth, newHeight, TextureFormat.RGBA32, false);
                        shaped.SetPixels32(pixels);
                        shaped.Apply(false);
                    }

                    byte[] colours = shaped.EncodeToJPG(JpgQuality);
                    byte[] mask = opaque ? null : AlphaMask(pixels, newWidth, newHeight);
                    // A small drawing (a plain card back) can be smaller as its own PNG: then that goes as it is.
                    if (!smaller && !crop && original.Length <= colours.Length + (mask?.Length ?? 0))
                    {
                        colours = original;
                        mask = null;
                    }

                    return ArtLibrary.PackShareCopy(colours, mask);
                }
                finally
                {
                    if (!ReferenceEquals(shaped, picture)) Discard(shaped);
                }
            }
            finally
            {
                Discard(picture);
            }
        }

        // SHARE-SMALL (owner, 2026-12-22: "smaller copies of the pictures"): a picture is made at most MaxSide pixels on
        // its longest side, each new pixel the average of the pixels it covers (weighted by how see-through they are, so
        // see-through edges do not turn dark).
        private static Color32[] Shrink(Color32[] source, int width, int height, int newWidth, int newHeight)
        {
            double stepX = (double)width / newWidth;
            double stepY = (double)height / newHeight;
            // Across: sums of colour times alpha, and of alpha, for each new column of each old row.
            double[] across = new double[newWidth * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < newWidth; x++)
                {
                    double start = x * stepX;
                    double end = Math.Min(start + stepX, width);
                    double r = 0, g = 0, b = 0, a = 0;
                    for (int i = (int)start; i < end; i++)
                    {
                        double weight = Math.Min(end, i + 1) - Math.Max(start, i);
                        Color32 c = source[y * width + i];
                        double alpha = c.a * weight;
                        r += c.r * alpha;
                        g += c.g * alpha;
                        b += c.b * alpha;
                        a += alpha;
                    }

                    int at = (y * newWidth + x) * 4;
                    across[at] = r;
                    across[at + 1] = g;
                    across[at + 2] = b;
                    across[at + 3] = a;
                }
            }

            Color32[] result = new Color32[newWidth * newHeight];
            double area = stepX * stepY;
            for (int y = 0; y < newHeight; y++)
            {
                double start = y * stepY;
                double end = Math.Min(start + stepY, height);
                for (int x = 0; x < newWidth; x++)
                {
                    double r = 0, g = 0, b = 0, a = 0;
                    for (int j = (int)start; j < end; j++)
                    {
                        double weight = Math.Min(end, j + 1) - Math.Max(start, j);
                        int at = (j * newWidth + x) * 4;
                        r += across[at] * weight;
                        g += across[at + 1] * weight;
                        b += across[at + 2] * weight;
                        a += across[at + 3] * weight;
                    }

                    result[y * newWidth + x] = a <= 0
                        ? new Color32(0, 0, 0, 0)
                        : new Color32(ToByte(r / a), ToByte(g / a), ToByte(b / a), ToByte(a / area));
                }
            }

            return result;
        }

        private static byte ToByte(double value) => (byte)Math.Max(0, Math.Min(255, (int)Math.Round(value)));

        // SHARE-ALPHA: a picture with see-through parts (a card with round corners) went as its full PNG, about 1.2 MB a
        // card. Its colours now go as a JPG like an opaque picture's, its see-through parts as a grey PNG of a few KB.
        private static byte[] AlphaMask(Color32[] pixels, int width, int height)
        {
            Texture2D mask = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                Color32[] grey = new Color32[pixels.Length];
                for (int i = 0; i < pixels.Length; i++)
                {
                    byte a = pixels[i].a;
                    grey[i] = new Color32(a, a, a, 255);
                }

                mask.SetPixels32(grey);
                mask.Apply(false);
                return mask.EncodeToPNG();
            }
            finally
            {
                Discard(mask);
            }
        }

        // A copy made before SHARE-SMALL (a plain JPG or PNG, at full size) is made again.
        private static bool IsOldCopy(string share)
        {
            byte[] start = new byte[ArtLibrary.ShareCopyMark.Length];
            using (FileStream stream = File.OpenRead(share))
            {
                if (stream.Read(start, 0, start.Length) != start.Length) return true;
            }

            for (int i = 0; i < start.Length; i++)
            {
                if (start[i] != ArtLibrary.ShareCopyMark[i]) return true;
            }

            return false;
        }

        private static void Discard(Texture2D texture)
        {
            if (texture == null) return;
            if (UnityEngine.Application.isPlaying) UnityEngine.Object.Destroy(texture);
            else UnityEngine.Object.DestroyImmediate(texture);
        }
    }
}
