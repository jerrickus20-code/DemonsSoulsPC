using System.Runtime.CompilerServices;

namespace DemonsSoulsPC.App.Models
{
    // HardwareInfo and GpuAdapter are defined in GameInfo.cs. The laptop flag and the video memory live here, beside them
    // (GameInfo.cs is not partial), and are read through the extension methods below.
    public static class HardwareExtras
    {
        sealed class Box { public bool Laptop; }
        sealed class Mem { public long VramMb; }

        static readonly ConditionalWeakTable<HardwareInfo, Box> Laptops = new ConditionalWeakTable<HardwareInfo, Box>();
        static readonly ConditionalWeakTable<GpuAdapter, Mem> Vram = new ConditionalWeakTable<GpuAdapter, Mem>();

        public static void SetLaptop(this HardwareInfo pc, bool laptop) => Laptops.GetOrCreateValue(pc).Laptop = laptop;

        // A laptop (or tablet / all-in-one battery PC): chassis type, battery, or a Laptop / Max-Q / Mobile GPU name.
        public static bool IsLaptop(this HardwareInfo pc)
        {
            if (Laptops.TryGetValue(pc, out var b) && b.Laptop) return true;
            var gpu = pc.SelectedGpu;
            return gpu != null && NameSaysLaptop(gpu.Name);
        }

        public static bool NameSaysLaptop(string name)
        {
            var n = (name ?? "").ToLowerInvariant();
            return n.Contains("laptop") || n.Contains("max-q") || n.Contains("mobile");
        }

        public static void SetVramMb(this GpuAdapter gpu, long mb) => Vram.GetOrCreateValue(gpu).VramMb = mb;

        // Dedicated video memory of the card in MB, 0 when unknown.
        public static long VramMb(this GpuAdapter? gpu) => gpu != null && Vram.TryGetValue(gpu, out var m) ? m.VramMb : 0;

        public static long VramMb(this HardwareInfo pc) => pc.SelectedGpu.VramMb();

        // True only when the memory is known and 8 GB or less (a 8 GB card reports 8188-8192 MB; 8.5 GB of slack).
        public static bool HasLowVram(this HardwareInfo pc)
        {
            long mb = pc.VramMb();
            return mb > 0 && mb <= 8704;
        }
    }
}
