using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using UELib.Flags;

namespace UELib
{
    /// <summary>
    /// Unpacks the chunks of a compressed package, so that it can be read like any other package.
    /// </summary>
    public static class UnrealPackageDecompressor
    {
        /// <returns>the whole package without compression, or null if we don't know the compression that it uses.</returns>
        internal static byte[]? Decompress(IUnrealStream stream, in UnrealPackage.PackageFileSummary summary)
        {
            var chunks = summary.CompressedChunks;
            var flags = (CompressionFlags)summary.CompressionFlags;
            if (flags != CompressionFlags.ZLO && flags != CompressionFlags.ZLIB)
            {
                return null;
            }

            long headerSize = chunks.Min(chunk => chunk.UncompressedOffset);
            var data = new byte[chunks.Max(chunk => chunk.UncompressedOffset + chunk.UncompressedSize)];

            // Everything before the first chunk isn't compressed
            var header = new byte[chunks.Min(chunk => chunk.CompressedOffset)];
            stream.Seek(0, SeekOrigin.Begin);
            ReadExactly(stream, header, 0, header.Length);
            WriteHeader(summary, header, data, (int)headerSize);

            foreach (var chunk in chunks)
            {
                stream.Seek(chunk.CompressedOffset, SeekOrigin.Begin);
                stream.ReadStruct(out CompressedChunkHeader chunkHeader);
                if (chunkHeader.Tag != UnrealPackage.Signature || chunkHeader.Summary.UncompressedSize != chunk.UncompressedSize)
                {
                    return null;
                }

                var offset = (int)chunk.UncompressedOffset;
                foreach (var block in chunkHeader.Chunks)
                {
                    var input = new byte[block.CompressedSize];
                    ReadExactly(stream, input, 0, input.Length);
                    if (flags == CompressionFlags.ZLO)
                    {
                        DecompressLZO(input, data, offset, block.UncompressedSize);
                    }
                    else
                    {
                        DecompressZLIB(input, data, offset, block.UncompressedSize);
                    }

                    offset += block.UncompressedSize;
                }
            }

            return data;
        }

        /// <summary>
        /// Copies the header without the list of chunks, so that the game sees a normal package if this gets saved.
        /// </summary>
        private static void WriteHeader(in UnrealPackage.PackageFileSummary summary, byte[] header, byte[] data, int headerSize)
        {
            var flagsOffset = (int)summary.CompressionFlagsOffset;
            var chunksEnd = (int)summary.CompressedChunksEndOffset;

            // No flags, and no chunks
            int restOffset = flagsOffset + sizeof(uint) + sizeof(int);
            Buffer.BlockCopy(header, 0, data, 0, flagsOffset);
            Buffer.BlockCopy(header, chunksEnd, data, restOffset,
                Math.Min(header.Length - chunksEnd, headerSize - restOffset));

            const uint storeCompressed = 0x02000000U;
            uint packageFlags = BitConverter.ToUInt32(header, (int)summary.PackageFlagsOffset) & ~storeCompressed;
            BitConverter.GetBytes(packageFlags).CopyTo(data, (int)summary.PackageFlagsOffset);
        }

        private static void ReadExactly(IUnrealStream stream, byte[] buffer, int index, int count)
        {
            while (count > 0)
            {
                int read = stream.Read(buffer, index, count);
                if (read <= 0)
                {
                    throw new EndOfStreamException();
                }

                index += read;
                count -= read;
            }
        }

        private static void DecompressZLIB(byte[] input, byte[] output, int index, int count)
        {
            // Skip the two bytes of the zlib header, .NET Framework only knows deflate.
            using var stream = new DeflateStream(new MemoryStream(input, 2, input.Length - 2), CompressionMode.Decompress);
            while (count > 0)
            {
                int read = stream.Read(output, index, count);
                if (read <= 0)
                {
                    throw new EndOfStreamException();
                }

                index += read;
                count -= read;
            }
        }

        /// <summary>
        /// Decompresses a block of LZO1X. Every instruction copies something that was already written,
        /// and up to 3 new bytes after it. Longer runs of new bytes have their own instruction.
        /// </summary>
        public static void DecompressLZO(byte[] input, byte[] output, int index, int count)
        {
            var ip = 0;
            int op = index;
            int end = index + count;

            // How many new bytes came with the last instruction, 4 is a long run.
            var state = 0;
            if (input[0] > 17)
            {
                int length = input[ip++] - 17;
                CopyInput(length);
                state = Math.Min(length, 4);
            }

            while (true)
            {
                int instruction = input[ip++];
                int length;
                int distance;
                int trailing;

                if (instruction < 16)
                {
                    if (state == 0)
                    {
                        CopyInput(ReadLength(instruction, 15) + 3);
                        state = 4;
                        continue;
                    }

                    trailing = instruction & 3;
                    distance = (instruction >> 2) + (input[ip++] << 2) + (state == 4 ? 0x801 : 1);
                    length = state == 4 ? 3 : 2;
                }
                else if (instruction < 32)
                {
                    length = ReadLength(instruction & 7, 7) + 2;
                    int operand = ReadUInt16();
                    trailing = operand & 3;
                    distance = ((instruction & 8) << 11) + (operand >> 2);
                    if (distance == 0)
                    {
                        break;
                    }

                    distance += 0x4000;
                }
                else if (instruction < 64)
                {
                    length = ReadLength(instruction & 31, 31) + 2;
                    int operand = ReadUInt16();
                    trailing = operand & 3;
                    distance = (operand >> 2) + 1;
                }
                else
                {
                    trailing = instruction & 3;
                    distance = ((instruction >> 2) & 7) + (input[ip++] << 3) + 1;
                    length = (instruction >> 5) + 1;
                }

                if (op - distance < index || op + length > end)
                {
                    throw new InvalidDataException("Bad LZO data");
                }

                // Byte by byte, because it can copy from what it's writing
                for (int from = op - distance; length > 0; --length)
                {
                    output[op++] = output[from++];
                }

                CopyInput(trailing);
                state = trailing;
            }

            if (op != end)
            {
                throw new InvalidDataException("Bad LZO data");
            }

            void CopyInput(int length)
            {
                if (op + length > end)
                {
                    throw new InvalidDataException("Bad LZO data");
                }

                Buffer.BlockCopy(input, ip, output, op, length);
                ip += length;
                op += length;
            }

            int ReadLength(int length, int max)
            {
                if (length != 0)
                {
                    return length;
                }

                while (input[ip] == 0)
                {
                    length += 255;
                    ++ip;
                }

                return length + max + input[ip++];
            }

            int ReadUInt16()
            {
                int value = input[ip] | (input[ip + 1] << 8);
                ip += 2;
                return value;
            }
        }
    }
}
