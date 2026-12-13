using System.Buffers.Binary;
using System.IO;
using System.IO.Packaging;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Resources;
using System.Xml.Linq;
using Xunit;

namespace Cclean.Portable.Tests;

public sealed class BrandingIconTests
{
    private const int IcoHeaderSize = 6;
    private const int IcoDirectoryEntrySize = 16;
    private const ushort IcoTypeIcon = 1;
    private const int MinimumPngFrameBytes = 33;
    private const int MinReasonableIconBytes = 10 * 1024;
    private const int MaxReasonableIconBytes = 512 * 1024;
    private const string ExpectedIconRelativePath = @"Assets\cclean.ico";
    private const string IconPackUriString = "pack://application:,,,/C-Clean-Portable;component/Assets/cclean.ico";

    private static readonly int[] ExpectedFrameSizes = [16, 24, 32, 48, 64, 128, 256];
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] IhdrChunkTag = [(byte)'I', (byte)'H', (byte)'D', (byte)'R'];

    [Fact]
    public void BrandingIcon_DiskAsset_HasValidIcoContainerAndSevenMultiDpiPngFrames()
    {
        string iconPath = GetDiskIconPath();
        Assert.True(File.Exists(iconPath), $"Expected icon file at '{iconPath}'.");

        byte[] icoBytes = File.ReadAllBytes(iconPath);
        Assert.InRange(icoBytes.Length, MinReasonableIconBytes + 1, MaxReasonableIconBytes - 1);

        IReadOnlyList<IcoDirectoryEntry> entries = ParseIcoDirectory(icoBytes);
        Assert.Equal(ExpectedFrameSizes.Length, entries.Count);

        int[] actualSizes = entries.Select(entry => entry.Width).OrderBy(size => size).ToArray();
        Assert.Equal(ExpectedFrameSizes, actualSizes);

        int minimumPayloadOffset = IcoHeaderSize + (entries.Count * IcoDirectoryEntrySize);
        foreach (IcoDirectoryEntry entry in entries)
        {
            Assert.Equal(entry.Width, entry.Height);
            Assert.Equal((ushort)32, entry.BitCount);
            Assert.True(entry.PayloadOffset >= minimumPayloadOffset);
            Assert.True(entry.PayloadLength >= MinimumPngFrameBytes);
            Assert.True((long)entry.PayloadOffset + entry.PayloadLength <= icoBytes.Length);

            ReadOnlySpan<byte> payload = icoBytes.AsSpan(entry.PayloadOffset, entry.PayloadLength);
            AssertValidRgbaPngHeader(payload, entry.Width, entry.Height);
        }
    }

    [Fact]
    public void BrandingIcon_AllFrames_DecodeWithVisibleArtworkAndTransparentCorners()
    {
        byte[] icoBytes = File.ReadAllBytes(GetDiskIconPath());

        RunOnStaThread(() =>
        {
            using MemoryStream stream = new(icoBytes, writable: false);
            IconBitmapDecoder decoder = new(
                stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            Assert.Equal(ExpectedFrameSizes.Length, decoder.Frames.Count);
            int[] decodedSizes = decoder.Frames.Select(frame => frame.PixelWidth).OrderBy(size => size).ToArray();
            Assert.Equal(ExpectedFrameSizes, decodedSizes);

            foreach (BitmapFrame frame in decoder.Frames)
            {
                AssertFrameHasVisiblePixelsAndTransparentCorners(frame);
            }
        });
    }

    [Fact]
    public void BrandingIcon_EmbeddedWpfPackResource_ResolvesAndMatchesDiskAsset()
    {
        byte[] diskBytes = File.ReadAllBytes(GetDiskIconPath());
        byte[]? embeddedBytes = null;

        RunOnStaThread(() =>
        {
            Assembly portableAssembly = typeof(App).Assembly;
            Assert.Equal("C-Clean-Portable", portableAssembly.GetName().Name);
            _ = PackUriHelper.UriSchemePack;

            Uri packUri = new(IconPackUriString, UriKind.Absolute);
            StreamResourceInfo? resourceInfo = Application.GetResourceStream(packUri);
            Assert.NotNull(resourceInfo);
            Assert.NotNull(resourceInfo.Stream);

            using Stream resourceStream = resourceInfo.Stream;
            using MemoryStream buffer = new();
            resourceStream.CopyTo(buffer);
            embeddedBytes = buffer.ToArray();
        });

        Assert.NotNull(embeddedBytes);
        Assert.Equal(diskBytes, embeddedBytes);
    }

    [Fact]
    public void PortableProjectFile_DeclaresApplicationIconAndWpfResource()
    {
        string projectPath = Path.Combine(LocateRepositoryRoot(), "src", "Cclean.Portable", "Cclean.Portable.csproj");
        Assert.True(File.Exists(projectPath), $"Expected project file at '{projectPath}'.");

        XDocument document = XDocument.Load(projectPath);
        XElement? root = document.Root;
        Assert.NotNull(root);

        XElement? applicationIcon = root
            .Descendants()
            .FirstOrDefault(element => string.Equals(element.Name.LocalName, "ApplicationIcon", StringComparison.Ordinal));
        Assert.NotNull(applicationIcon);
        Assert.Equal(ExpectedIconRelativePath, applicationIcon.Value.Trim());

        bool declaresIconResource = root
            .Descendants()
            .Where(element => string.Equals(element.Name.LocalName, "Resource", StringComparison.Ordinal))
            .Any(element => string.Equals(
                element.Attribute("Include")?.Value.Trim(),
                ExpectedIconRelativePath,
                StringComparison.OrdinalIgnoreCase));
        Assert.True(declaresIconResource, $"Expected <Resource Include=\"{ExpectedIconRelativePath}\" /> in Cclean.Portable.csproj.");
    }

    private static IReadOnlyList<IcoDirectoryEntry> ParseIcoDirectory(byte[] icoBytes)
    {
        Assert.True(icoBytes.Length >= IcoHeaderSize);

        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(0, 2));
        ushort resourceType = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(2, 2));
        ushort frameCount = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(4, 2));

        Assert.Equal((ushort)0, reserved);
        Assert.Equal(IcoTypeIcon, resourceType);
        Assert.Equal((ushort)ExpectedFrameSizes.Length, frameCount);
        Assert.True(icoBytes.Length >= IcoHeaderSize + (frameCount * IcoDirectoryEntrySize));

        List<IcoDirectoryEntry> entries = new(frameCount);
        for (int index = 0; index < frameCount; index++)
        {
            int entryOffset = IcoHeaderSize + (index * IcoDirectoryEntrySize);
            ReadOnlySpan<byte> entrySpan = icoBytes.AsSpan(entryOffset, IcoDirectoryEntrySize);

            // Windows ICO header encodes 256px dimensions as byte value 0.
            int width = entrySpan[0] == 0 ? 256 : entrySpan[0];
            int height = entrySpan[1] == 0 ? 256 : entrySpan[1];
            ushort bitCount = BinaryPrimitives.ReadUInt16LittleEndian(entrySpan.Slice(6, 2));
            int payloadLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(entrySpan.Slice(8, 4)));
            int payloadOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(entrySpan.Slice(12, 4)));

            entries.Add(new IcoDirectoryEntry(width, height, bitCount, payloadLength, payloadOffset));
        }

        return entries;
    }

    private static void AssertValidRgbaPngHeader(ReadOnlySpan<byte> payload, int expectedWidth, int expectedHeight)
    {
        Assert.True(
            payload.Slice(0, PngSignature.Length).SequenceEqual(PngSignature),
            $"Frame {expectedWidth}x{expectedHeight} does not begin with a valid PNG signature.");

        uint ihdrLength = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(8, 4));
        Assert.Equal(13u, ihdrLength);
        Assert.True(payload.Slice(12, 4).SequenceEqual(IhdrChunkTag));

        int pngWidth = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(16, 4)));
        int pngHeight = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(20, 4)));
        byte bitDepth = payload[24];
        byte colorType = payload[25];

        Assert.Equal(expectedWidth, pngWidth);
        Assert.Equal(expectedHeight, pngHeight);
        Assert.Equal((byte)8, bitDepth);
        Assert.Equal((byte)6, colorType);
    }

    private static void AssertFrameHasVisiblePixelsAndTransparentCorners(BitmapFrame frame)
    {
        Assert.Equal(frame.PixelWidth, frame.PixelHeight);

        BitmapSource bgraSource = frame.Format == PixelFormats.Bgra32
            ? frame
            : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0.0);

        int width = bgraSource.PixelWidth;
        int height = bgraSource.PixelHeight;
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        bgraSource.CopyPixels(pixels, stride, 0);

        int visibleColoredPixels = 0;
        for (int index = 0; index < pixels.Length; index += 4)
        {
            byte alpha = pixels[index + 3];
            bool hasColor = (pixels[index] | pixels[index + 1] | pixels[index + 2]) != 0;
            if (alpha > 0 && hasColor)
            {
                visibleColoredPixels++;
            }
        }

        Assert.True(visibleColoredPixels > 0, $"Frame {width}x{height} contained no visible non-transparent pixels.");

        byte topLeftAlpha = pixels[3];
        byte topRightAlpha = pixels[((width - 1) * 4) + 3];
        byte bottomLeftAlpha = pixels[((height - 1) * stride) + 3];
        byte bottomRightAlpha = pixels[((height - 1) * stride) + ((width - 1) * 4) + 3];
        Assert.Equal((byte)0, topLeftAlpha);
        Assert.Equal((byte)0, topRightAlpha);
        Assert.Equal((byte)0, bottomLeftAlpha);
        Assert.Equal((byte)0, bottomRightAlpha);
    }

    private static string GetDiskIconPath() =>
        Path.Combine(LocateRepositoryRoot(), "src", "Cclean.Portable", "Assets", "cclean.ico");

    private static string LocateRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "cclean.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate repository root containing 'cclean.sln' starting from '{AppContext.BaseDirectory}'.");
    }

    private static void RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? capturedException = null;
        Thread staThread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                capturedException = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true
        };

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        staThread.Join();

        capturedException?.Throw();
    }

    private readonly record struct IcoDirectoryEntry(
        int Width,
        int Height,
        ushort BitCount,
        int PayloadLength,
        int PayloadOffset);
}
