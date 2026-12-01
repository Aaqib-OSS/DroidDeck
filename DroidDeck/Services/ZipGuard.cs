using System;
using System.IO;

namespace DroidDeck.Services
{
    /// <summary>Conferencia de um zip hostil antes de abri-lo (icones e plugins).</summary>
    internal static class ZipGuard
    {
        /// <summary>
        /// Le o indice do zip antes do ZipArchive, que carregaria na memoria quantas entradas
        /// viessem, e reconhece entradas criptografadas (que ele nao informa).
        /// </summary>
        public static void CheckDirectory(Stream stream, int maxEntries, Func<Exception> invalid,
            Func<Exception> tooMany, Func<Exception> encrypted)
        {
            var head = new byte[4];
            stream.Position = 0;
            if (stream.ReadAtLeast(head, 4, throwOnEndOfStream: false) < 4 ||
                !head.AsSpan().SequenceEqual(new byte[] { 0x50, 0x4B, 0x03, 0x04 }))
                throw invalid();

            // O registro final fica no fim, antes de um comentario de ate 64 KB.
            var tail = new byte[(int)Math.Min(stream.Length, 65_557)];
            var tailStart = stream.Length - tail.Length;
            stream.Position = tailStart;
            stream.ReadExactly(tail);
            var end = -1;
            for (var i = tail.Length - 22; i >= 0 && end < 0; i--)
                if (BitConverter.ToUInt32(tail, i) == 0x06054B50) end = i;
            if (end < 0) throw invalid();

            long offset = BitConverter.ToUInt32(tail, end + 16);
            // As mesmas tres condicoes do ZipArchive: faltando uma, ele leria outro indice.
            if (offset == uint.MaxValue || BitConverter.ToUInt16(tail, end + 10) == ushort.MaxValue ||
                BitConverter.ToUInt16(tail, end + 4) == ushort.MaxValue)
            {
                // Zip64: o localizador vem logo antes e aponta para o registro com o indice.
                var locator = new byte[20];
                var locatorAt = tailStart + end - 20;
                if (locatorAt < 0) throw invalid();
                stream.Position = locatorAt;
                stream.ReadExactly(locator);
                if (BitConverter.ToUInt32(locator, 0) != 0x07064B50) throw invalid();
                var recordAt = BitConverter.ToInt64(locator, 8);
                var record = new byte[56];
                if (recordAt < 0 || recordAt > stream.Length - record.Length) throw invalid();
                stream.Position = recordAt;
                stream.ReadExactly(record);
                if (BitConverter.ToUInt32(record, 0) != 0x06064B50) throw invalid();
                offset = BitConverter.ToInt64(record, 48);
            }
            if (offset < 0 || offset >= stream.Length) throw invalid();

            // Como o ZipArchive: le registro por registro enquanto a assinatura bater.
            var header = new byte[46];
            var count = 0;
            stream.Position = offset;
            while (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length &&
                   BitConverter.ToUInt32(header, 0) == 0x02014B50)
            {
                if (++count > maxEntries) throw tooMany();
                var flags = BitConverter.ToUInt16(header, 8);
                var method = BitConverter.ToUInt16(header, 10);
                // Bit 0: criptografada. Metodo 99: AES.
                if ((flags & 1) != 0 || method == 99) throw encrypted();
                stream.Position += BitConverter.ToUInt16(header, 28) + BitConverter.ToUInt16(header, 30) +
                                   BitConverter.ToUInt16(header, 32);
            }
        }
    }
}
