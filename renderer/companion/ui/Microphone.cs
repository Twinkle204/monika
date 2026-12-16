using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;

// One minute of 16 kHz mono PCM. Keep both buffers pinned until the driver releases them.
sealed class Microphone : IDisposable {
    const int Capacity = 32000 * 60;
    [StructLayout(LayoutKind.Sequential, Pack=2)]
    struct Format {
        public ushort Tag, Channels;
        public uint SampleRate, ByteRate;
        public ushort BlockAlign, Bits, Extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Header {
        public IntPtr Data;
        public uint Length, Recorded;
        public IntPtr User;
        public uint Flags, Loops;
        public IntPtr Next, Reserved;
    }

    [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr handle, uint device, ref Format format, IntPtr callback, IntPtr state, uint flags);
    [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInStart(IntPtr device);
    [DllImport("winmm.dll")] static extern int waveInReset(IntPtr device);
    [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveInClose(IntPtr device);
    static readonly int Size = Marshal.SizeOf(typeof(Header));
    IntPtr handle, data, header;
    bool prepared;

    public Microphone() {
        var format = new Format { Tag=1, Channels=1, SampleRate=16000, ByteRate=32000, BlockAlign=2, Bits=16 };
        if (waveInOpen(out handle, uint.MaxValue, ref format, IntPtr.Zero, IntPtr.Zero, 0) != 0)
            throw new InvalidOperationException();
        try {
            data = Marshal.AllocHGlobal(Capacity);
            header = Marshal.AllocHGlobal(Size);
            Marshal.StructureToPtr(new Header { Data=data, Length=Capacity }, header, false);
            prepared = waveInPrepareHeader(handle, header, Size) == 0;
            if (!prepared || waveInAddBuffer(handle, header, Size) != 0 || waveInStart(handle) != 0)
                throw new InvalidOperationException();
        } catch { Dispose(); throw; }
    }

    public byte[] Finish() {
        if (waveInReset(handle) != 0) throw new InvalidOperationException();
        var info = (Header)Marshal.PtrToStructure(header, typeof(Header));
        int n = checked((int)info.Recorded);
        if (n < 9000 || n > Capacity) return null;
        byte[] pcm = new byte[n];
        Marshal.Copy(data, pcm, 0, n);
        using (var buffer = new MemoryStream())
        using (var w = new BinaryWriter(buffer)) {
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + n);
            w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write(n); w.Write(pcm);
            return buffer.ToArray();
        }
    }

    public void Dispose() {
        if (handle == IntPtr.Zero) return;
        waveInReset(handle);
        if (prepared && waveInUnprepareHeader(handle, header, Size) != 0) return;
        waveInClose(handle);
        handle = IntPtr.Zero;
        Marshal.FreeHGlobal(header);
        Marshal.FreeHGlobal(data);
    }
}
