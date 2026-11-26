// Based on ResourcePackConverter (MIT, agentdid127 and Hypixel).
using System.Buffers;
using ImageMagick;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal sealed class TextureCanvas : IDisposable {
    IMagickImage<ushort> _source;
    IMagickImage<ushort> _canvas;
    readonly string _location;
    int _defaultWidth;
    int _defaultHeight;
    bool _replacePixels;

    public TextureCanvas(int? defaultWidth, int? defaultHeight, PackVfs vfs, string path) {
        using Stream stream = vfs.OpenRead(path);
        _source = new MagickImage(stream);
        try {
            Normalize(_source);
            _defaultWidth = defaultWidth ?? checked((int)_source.Width);
            _defaultHeight = defaultHeight ?? checked((int)_source.Height);
            if (_defaultWidth <= 0 || _defaultHeight <= 0) {
                throw new InvalidDataException($"图像 \"{path}\" 的基准尺寸无效。");
            }
        } catch {
            _source.Dispose();
            throw;
        }
        _canvas = _source;
        _location = path;
    }

    public int Width => checked((int)_source.Width);
    public int Height => checked((int)_source.Height);
    public double WidthMultiplier => (double)Width / _defaultWidth;
    public double HeightMultiplier => (double)Height / _defaultHeight;
    public bool IsPowerOfTwo => PowerOfTwo(Width) && PowerOfTwo(Height);
    public bool IsSquare => Width == Height;
    public int ScaleX(int x) => (int)(x * WidthMultiplier);
    public int ScaleY(int y) => (int)(y * HeightMultiplier);
    public int ScaleWidth(int width) => (int)(width * WidthMultiplier);
    public int ScaleHeight(int height) => (int)(height * HeightMultiplier);

    public static bool TryGetDimensions(PackVfs vfs, string path, out int width, out int height) {
        using Stream stream = vfs.OpenRead(path);
        MagickImageInfo info = new(stream);
        width = checked((int)info.Width);
        height = checked((int)info.Height);
        return width > 0 && height > 0;
    }

    public static void Normalize(IMagickImage<ushort> image) {
        image.ColorSpace = ColorSpace.sRGB;
        image.ColorType = ColorType.TrueColorAlpha;
        image.Alpha(AlphaOption.On);
    }

    public void NewImage(int width, int height) {
        int w = ScaleWidth(width);
        int h = ScaleHeight(height);
        if (width <= 0 || height <= 0 || w <= 0 || h <= 0) {
            throw new InvalidDataException($"无法为 \"{ _location }\" 创建缩放画布 {width}x{height}。");
        }
        ReplaceCanvas(new MagickImage(MagickColors.Transparent, (uint)w, (uint)h));
        _replacePixels = false;
    }

    public void SubImage(int x, int y, int x2, int y2, int destinationX = 0, int destinationY = 0) =>
        CopyRegion(x, y, x2, y2, destinationX, destinationY, vertical: false, horizontal: false);

    public void SubImage(int x, int y, int x2, int y2, int destinationX, int destinationY, bool flip) =>
        CopyRegion(x, y, x2, y2, destinationX, destinationY, vertical: flip, horizontal: !flip);

    public void SubImage(int x, int y, int x2, int y2, int destinationX, int destinationY, int flip) =>
        CopyRegion(x, y, x2, y2, destinationX, destinationY, vertical: flip == 1, horizontal: flip == 1);

    public void SubImageSized(int x, int y, int width, int height, int destinationX = 0, int destinationY = 0) =>
        SubImage(x, y, checked(x + width), checked(y + height), destinationX, destinationY);

    public byte[] RenderSliceBytes(int x, int y, int width, int height) {
        IMagickImage<ushort> saved = _canvas;
        bool savedReplace = _replacePixels;
        _canvas = _source;
        try {
            NewImage(width, height);
            SubImageSized(x, y, width, height);
            return ToPngBytes();
        } finally {
            if (!ReferenceEquals(_canvas, _source) && !ReferenceEquals(_canvas, saved)) {
                _canvas.Dispose();
            }
            _canvas = saved;
            _replacePixels = savedReplace;
        }
    }

    public void SaveSlice(PackVfs vfs, int x, int y, int width, int height, string path, bool recordImage = true) {
        vfs.WriteBytes(path, RenderSliceBytes(x, y, width, height), recordImage);
    }

    public void FillEmpty(int x, int y, int width, int height) {
        if (!ReferenceEquals(_canvas, _source)) ReplaceCanvas(_source.Clone());
        Normalize(_canvas);
        int sx = Math.Max(0, ScaleX(x));
        int sy = Math.Max(0, ScaleY(y));
        int right = Math.Min((int)_canvas.Width, checked(ScaleX(x) + ScaleWidth(width)));
        int bottom = Math.Min((int)_canvas.Height, checked(ScaleY(y) + ScaleHeight(height)));
        if (right > sx && bottom > sy) {
            using IPixelCollection<ushort> pixels = _canvas.GetPixels();
            int channels = (int)pixels.Channels;
            int count = checked((right - sx) * channels);
            ushort[] empty = ArrayPool<ushort>.Shared.Rent(count);
            try {
                empty.AsSpan(0, count).Clear();
                for (int row = sy; row < bottom; row++) {
                    pixels.SetArea(sx, row, (uint)(right - sx), 1, empty.AsSpan(0, count));
                }
            } finally {
                ArrayPool<ushort>.Shared.Return(empty);
            }
        }
        CommitSource(_defaultWidth, _defaultHeight);
        _replacePixels = true;
    }

    public void AddImage(PackVfs vfs, string path, int x, int y) {
        if (!vfs.FileExists(path)) return;
        using Stream stream = vfs.OpenRead(path);
        using MagickImage image = new(stream);
        Normalize(image);
        AddImage(image, x, y);
    }

    public void AddImage(TextureCanvas other, int x, int y) {
        AddImage(other._canvas, x, y);
    }

    public void CommitCanvas(int newDefaultWidth, int newDefaultHeight) {
        if (newDefaultWidth <= 0 || newDefaultHeight <= 0) {
            throw new ArgumentOutOfRangeException(nameof(newDefaultWidth));
        }
        CommitSource(newDefaultWidth, newDefaultHeight);
        _replacePixels = false;
    }

    public void Grayscale() {
        ReplaceCanvas(_source.Clone());
        Normalize(_canvas);
        using IPixelCollection<ushort> pixels = _canvas.GetPixels();
        int channels = (int)pixels.Channels;
        int rIdx = RequireChannelIndex(pixels, PixelChannel.Red);
        int gIdx = RequireChannelIndex(pixels, PixelChannel.Green);
        int bIdx = RequireChannelIndex(pixels, PixelChannel.Blue);
        ushort[] values = pixels.GetValues() ?? [];
        for (int i = 0; i < values.Length; i += channels) {
            int gray = (int)(0.299 * (values[i + rIdx] / 257) + 0.587 * (values[i + gIdx] / 257) + 0.114 * (values[i + bIdx] / 257));
            values[i + rIdx] = values[i + gIdx] = values[i + bIdx] = (ushort)(gray * 257);
        }
        pixels.SetPixels(values);
    }

    public void ColorizeGrayscale(int r, int g, int b) {
        if ((uint)r > 255 || (uint)g > 255 || (uint)b > 255) {
            throw new ArgumentOutOfRangeException(nameof(r));
        }
        ReplaceCanvas(_source.Clone());
        Normalize(_canvas);
        using IPixelCollection<ushort> pixels = _canvas.GetPixels();
        int channels = (int)pixels.Channels;
        int rIdx = RequireChannelIndex(pixels, PixelChannel.Red);
        int gIdx = RequireChannelIndex(pixels, PixelChannel.Green);
        int bIdx = RequireChannelIndex(pixels, PixelChannel.Blue);
        int? aIdx = (int?)pixels.GetChannelIndex(PixelChannel.Alpha);
        ushort[] values = pixels.GetValues() ?? [];
        for (int i = 0; i < values.Length; i += channels) {
            if (aIdx is int alpha && values[i + alpha] == 0) continue;
            int cr = values[i + rIdx] / 257;
            int cg = values[i + gIdx] / 257;
            int cb = values[i + bIdx] / 257;
            int gray = (cr == cg && cg == cb) ? cr : (int)(0.299 * cr + 0.587 * cg + 0.114 * cb);
            values[i + rIdx] = (ushort)(gray * r / 255 * 257);
            values[i + gIdx] = (ushort)(gray * g / 255 * 257);
            values[i + bIdx] = (ushort)(gray * b / 255 * 257);
        }
        pixels.SetPixels(values);
    }

    public byte[] ToPngBytes() {
        using MemoryStream output = new();
        _canvas.Write(output, MagickFormat.Png);
        return output.ToArray();
    }

    public void Store(PackVfs vfs, bool recordImage = true) => Store(vfs, _location, recordImage);

    public void Store(PackVfs vfs, string path, bool recordImage = true) {
        vfs.WriteBytes(path, ToPngBytes(), recordImage);
    }

    void AddImage(IMagickImage<ushort> image, int x, int y) {
        if (_replacePixels) {
            CopyClipped(image, ScaleX(x), ScaleY(y));
        } else {
            _canvas.Composite(image, ScaleX(x), ScaleY(y), CompositeOperator.Over);
        }
    }

    void CopyRegion(int x, int y, int x2, int y2, int destinationX, int destinationY, bool vertical, bool horizontal) {
        int sx = ScaleX(x);
        int sy = ScaleY(y);
        int width = (int)(x2 * WidthMultiplier - x * WidthMultiplier);
        int height = (int)(y2 * HeightMultiplier - y * HeightMultiplier);
        ValidateRegion(sx, sy, width, height);

        using IMagickImage<ushort> part = _source.CloneArea(sx, sy, (uint)width, (uint)height);
        part.ResetPage();
        if (vertical) part.Flip();
        if (horizontal) part.Flop();
        int dx = checked((int)Math.Floor((float)(destinationX * WidthMultiplier) + 0.5f));
        int dy = checked((int)Math.Floor((float)(destinationY * HeightMultiplier) + 0.5f));
        if (_replacePixels) {
            CopyClipped(part, dx, dy);
        } else {
            _canvas.Composite(part, dx, dy, CompositeOperator.Over);
        }
    }

    void CopyClipped(IMagickImage<ushort> image, int x, int y) {
        int sx = Math.Max(0, -x);
        int sy = Math.Max(0, -y);
        int width = Math.Min((int)image.Width - sx, (int)_canvas.Width - Math.Max(0, x));
        int height = Math.Min((int)image.Height - sy, (int)_canvas.Height - Math.Max(0, y));
        if (width <= 0 || height <= 0) return;
        _canvas.CopyPixels(image, new MagickGeometry(sx, sy, (uint)width, (uint)height), Math.Max(0, x), Math.Max(0, y));
    }

    void CommitSource(int defaultWidth, int defaultHeight) {
        if (!ReferenceEquals(_source, _canvas)) _source.Dispose();
        _source = _canvas;
        _defaultWidth = defaultWidth;
        _defaultHeight = defaultHeight;
    }

    void ValidateRegion(int x, int y, int width, int height) {
        if (x < 0 || y < 0 || width <= 0 || height <= 0 || (long)x + width > Width || (long)y + height > Height) {
            throw new InvalidDataException($"裁剪区域 ({x},{y},{width},{height}) 超出图像 \"{_location}\" 边界 ({Width}x{Height})。");
        }
    }

    void ReplaceCanvas(IMagickImage<ushort> replacement) {
        if (!ReferenceEquals(_canvas, _source)) _canvas.Dispose();
        _canvas = replacement;
    }

    static int RequireChannelIndex(IPixelCollection<ushort> pixels, PixelChannel channel) =>
        checked((int)(pixels.GetChannelIndex(channel) ?? throw new InvalidDataException($"图像缺少 {channel} 通道。")));

    static bool PowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;

    bool _disposed;

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        if (!ReferenceEquals(_canvas, _source)) _canvas.Dispose();
        _source.Dispose();
    }
}
