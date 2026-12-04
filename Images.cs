using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Foundation;
using Windows.Globalization;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace YiMa
{
    internal static class Images
    {
        internal static string PixelHash(BitmapSource bitmap, CancellationToken cancellation)
        {
            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            int width = converted.PixelWidth, height = converted.PixelHeight;
            int stride = checked(width * 4);
            const int rowsPerBlock = 64;
            var pixels = new byte[checked(stride * Math.Min(height, rowsPerBlock))];
            using (var hash = SHA256.Create())
            {
                byte[] dimensions = new byte[8];
                System.Buffer.BlockCopy(BitConverter.GetBytes(width), 0, dimensions, 0, 4);
                System.Buffer.BlockCopy(BitConverter.GetBytes(height), 0, dimensions, 4, 4);
                hash.TransformBlock(dimensions, 0, dimensions.Length, dimensions, 0);
                for (int y = 0; y < height; y += rowsPerBlock)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int rows = Math.Min(rowsPerBlock, height - y);
                    converted.CopyPixels(new Int32Rect(0, y, width, rows), pixels, stride, 0);
                    hash.TransformBlock(pixels, 0, stride * rows, pixels, 0);
                }
                hash.TransformFinalBlock(new byte[0], 0, 0);
                return Convert.ToBase64String(hash.Hash);
            }
        }

        internal static byte[] Png(BitmapSource bitmap, int maxSide)
        {
            double scale = (double)maxSide / Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
            if (scale < 1)
                bitmap = new TransformedBitmap(bitmap, new ScaleTransform(scale, scale));
            // 用像素副本去除源文件的元数据。
            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            int stride = converted.PixelWidth * 4;
            var pixels = new byte[stride * converted.PixelHeight];
            converted.CopyPixels(pixels, stride, 0);
            BitmapSource clean = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight,
                96, 96, PixelFormats.Bgra32, null, pixels, stride);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(clean));
            using (var buffer = new MemoryStream())
            {
                encoder.Save(buffer);
                return buffer.ToArray();
            }
        }

        internal static BitmapSource Read(Stream input)
        {
            var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(input,
                BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var bitmap = decoder.Frames[0];
            if ((long)bitmap.PixelWidth * bitmap.PixelHeight > 36000000)
                throw new InvalidOperationException("图片像素过多，请缩小到 3600 万像素以内。");
            bitmap.Freeze();
            return bitmap;
        }

        internal static async Task<string> ReadText(BitmapSource picture, string language, CancellationToken cancellation)
        {
            var engine = OcrEngine.TryCreateFromLanguage(new Language(language.Length == 0 ? "en-US" : language));
            if (engine == null && language.Length == 0) engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null)
                throw new InvalidOperationException("本机没有可用的 OCR 语言。可在 Windows 语言设置安装所需的识字语言包，或配置视觉模型。");

            byte[] bytes = await Task.Run(() => Png(picture, (int)OcrEngine.MaxImageDimension), cancellation);
            using (var stream = new InMemoryRandomAccessStream())
            {
                using (var writer = new DataWriter(stream))
                {
                    writer.WriteBytes(bytes);
                    await Complete<uint>(writer.StoreAsync(), cancellation);
                    writer.DetachStream();
                }
                stream.Seek(0);
                var decoder = await Complete(Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream), cancellation);
                using (var bitmap = await Complete(decoder.GetSoftwareBitmapAsync(), cancellation))
                {
                    var result = await Complete(engine.RecognizeAsync(bitmap), cancellation);
                    return string.Join("\n", result.Lines.Select(line => line.Text));
                }
            }
        }

        private static async Task<T> Complete<T>(IAsyncOperation<T> operation, CancellationToken cancellation)
        {
            try
            {
                while (operation.Status == AsyncStatus.Started)
                    await Task.Delay(15, cancellation);
                cancellation.ThrowIfCancellationRequested();
                return operation.GetResults();
            }
            catch (OperationCanceledException)
            {
                operation.Cancel();
                throw;
            }
        }
    }
}
