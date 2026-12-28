using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UELib;

namespace Eliot.UELib.Test;

[TestClass]
public class UnrealPackageDecompressorTests
{
    [TestMethod]
    public void TestLZO()
    {
        // 3 new bytes, copy 6 from 3 bytes back, end
        byte[] input = { 17 + 3, (byte)'a', (byte)'b', (byte)'c', 0xA8, 0x00, 0x11, 0x00, 0x00 };
        var output = new byte[9];
        UnrealPackageDecompressor.DecompressLZO(input, output, 0, output.Length);

        Assert.AreEqual("abcabcabc", Encoding.ASCII.GetString(output));
    }

    [TestMethod]
    public void TestBadLZO()
    {
        // Copies from before the start
        byte[] input = { 17 + 1, (byte)'a', 0xA8, 0x00, 0x11, 0x00, 0x00 };

        Assert.ThrowsExactly<InvalidDataException>(
            () => UnrealPackageDecompressor.DecompressLZO(input, new byte[9], 0, 9));
    }
}
