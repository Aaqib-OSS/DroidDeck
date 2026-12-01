using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using DroidDeck.Services;
using Xunit;

namespace DroidDeck.Tests
{
    public class ZipGuardTests
    {
        private const int RealEntries = 50;

        /// <summary>
        /// Um zip com dois indices: o de 32 bits aponta para um com uma entrada so, e o
        /// registro zip64 para o verdadeiro. O ZipArchive usa o zip64 quando o numero do disco
        /// e 0xFFFF, mesmo com o indice e a contagem de 32 bits preenchidos.
        /// </summary>
        private static byte[] TwoDirectories()
        {
            using var plain = new MemoryStream();
            using (var zip = new ZipArchive(plain, ZipArchiveMode.Create, leaveOpen: true))
                for (var i = 0; i < RealEntries; i++)
                    zip.CreateEntry($"f{i}.txt").Open().Dispose();
            var bytes = plain.ToArray();
            var end = bytes.Length - 22;
            long directory = BitConverter.ToUInt32(bytes, end + 16);
            var firstHeader = 46 + BitConverter.ToUInt16(bytes, (int)directory + 28)
                + BitConverter.ToUInt16(bytes, (int)directory + 30) + BitConverter.ToUInt16(bytes, (int)directory + 32);

            using var output = new MemoryStream();
            var writer = new BinaryWriter(output);
            writer.Write(bytes, 0, end);
            writer.Write(0u); // o indice verdadeiro acaba aqui
            var decoy = output.Position;
            writer.Write(bytes, (int)directory, firstHeader);
            var record = output.Position;
            writer.Write(0x06064B50u);
            writer.Write(44UL);
            writer.Write((ushort)45);
            writer.Write((ushort)45);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write((ulong)RealEntries);
            writer.Write((ulong)RealEntries);
            writer.Write((ulong)(end - directory));
            writer.Write((ulong)directory);
            writer.Write(0x07064B50u);
            writer.Write(0u);
            writer.Write((ulong)record);
            writer.Write(1u);
            writer.Write(0x06054B50u);
            writer.Write((ushort)0xFFFF);
            writer.Write((ushort)0xFFFF);
            writer.Write((ushort)RealEntries);
            writer.Write((ushort)RealEntries);
            writer.Write((uint)(end - directory));
            writer.Write((uint)decoy);
            writer.Write((ushort)0);
            return output.ToArray();
        }

        [Fact]
        public void LeOMesmoIndiceQueOZipArchive()
        {
            var data = TwoDirectories();
            using (var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read))
                Assert.Equal(RealEntries, zip.Entries.Count);

            Assert.Throws<NotSupportedException>(() => ZipGuard.CheckDirectory(new MemoryStream(data), 10,
                () => new InvalidDataException("invalid"), () => new NotSupportedException("too many"),
                () => new InvalidOperationException("encrypted")));
        }
    }
}
