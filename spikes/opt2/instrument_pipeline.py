"""TEMPORARY instrumentation of the video pipeline for measurement. Reverted with git checkout afterwards."""
p = "E:\\IA\\GPU_Enhancer\\src\\GpuEnhancer.Engine\\Video\\FfmpegPipePipeline.cs"


def swap(s, old, new):
    if s.count(old) != 1:
        raise SystemExit("not found exactly once: " + old[:70])
    return s.replace(old, new)


s = open(p, encoding="utf-8", newline="").read()
nl = "\r\n" if "\r\n" in s else "\n"
s = s.replace("\r\n", "\n")

s = swap(s, "    private const int QueueCapacity = 4;",
"""    private static readonly int QueueCapacity = int.TryParse(Environment.GetEnvironmentVariable("GPUENH_QUEUE"), out int q) ? q : 4;
    // TEMPORARY: accumulated milliseconds per stage.
    internal static class T
    {
        public static double WaitIn, Upscale, Interp, WaitOut, Pool, Copy, Read, ReaderPool, ReaderAdd, Write, WriterWait;
        public static void Reset() => WaitIn = Upscale = Interp = WaitOut = Pool = Copy = Read = ReaderPool = ReaderAdd = Write = WriterWait = 0;
        public static long Now() => Stopwatch.GetTimestamp();
        public static double Since(long t) => Stopwatch.GetElapsedTime(t).TotalMilliseconds;
    }""")

s = swap(s, "        var clock = Stopwatch.StartNew();\n        LastInterpolatorSize = (0, 0);",
         "        var clock = Stopwatch.StartNew();\n        T.Reset();\n        TimeSpan cpuStart = Process.GetCurrentProcess().TotalProcessorTime;\n        LastInterpolatorSize = (0, 0);")

s = swap(s,
"""            void Output(byte[] buffer)
            {
                outFull.Add(buffer, linked.Token);""",
"""            void Output(byte[] buffer)
            {
                long tOut = T.Now();
                outFull.Add(buffer, linked.Token);
                T.WaitOut += T.Since(tOut);""")
s = swap(s,
"""                try
                {
                    vsr!.Process(source, destination);
                }""",
"""                try
                {
                    long tUp = T.Now();
                    vsr!.Process(source, destination);
                    T.Upscale += T.Since(tUp);
                }""")
s = swap(s,
"""                    byte[] up = pools.Take(frameOut, linked.Token);
                    Upscale(buffer, up, frames);""",
"""                    long tPool = T.Now();
                    byte[] up = pools.Take(frameOut, linked.Token);
                    T.Pool += T.Since(tPool);
                    Upscale(buffer, up, frames);""")
s = swap(s,
"""                    byte[] copy = pools.Take(interpBytes, linked.Token);
                    if (last)""",
"""                    long tPool2 = T.Now();
                    byte[] copy = pools.Take(interpBytes, linked.Token);
                    T.Pool += T.Since(tPool2);
                    long tCopy = T.Now();
                    if (last)""")
s = swap(s,
"""                        if (result.Repeated) repeated++;
                    }
                    Emit(copy);""",
"""                        if (result.Repeated) repeated++;
                    }
                    T.Copy += T.Since(tCopy);
                    Emit(copy);""")
s = swap(s,
"""                foreach (byte[] raw in inFull.GetConsumingEnumerable(linked.Token))
                {
                    byte[] current = raw;""",
"""                while (true)
                {
                    long tIn = T.Now();
                    if (!inFull.TryTake(out byte[]? raw, Timeout.Infinite, linked.Token)) break;
                    T.WaitIn += T.Since(tIn);
                    byte[] current = raw;""")
s = swap(s,
"""                        byte[] up = pools.Take(frameOut, linked.Token);
                        Upscale(raw, up, decoded);""",
"""                        long tPool3 = T.Now();
                        byte[] up = pools.Take(frameOut, linked.Token);
                        T.Pool += T.Since(tPool3);
                        Upscale(raw, up, decoded);""")
s = swap(s,
"""                        IReadOnlyList<InterpolatedFrame> produced = interpolator!.Push(current, wanted);""",
"""                        long tInterp = T.Now();
                        IReadOnlyList<InterpolatedFrame> produced = interpolator!.Push(current, wanted);
                        T.Interp += T.Since(tInterp);""")
s = swap(s,
"""            decoder.WaitForExit();
            encoder.WaitForExit();
""",
"""            decoder.WaitForExit();
            encoder.WaitForExit();
            if (Environment.GetEnvironmentVariable("GPUENH_TIMING") == "1")
            {
                double total = clock.Elapsed.TotalMilliseconds;
                double own = (Process.GetCurrentProcess().TotalProcessorTime - cpuStart).TotalMilliseconds;
                Console.Error.WriteLine(FormattableString.Invariant(
                    $"TIMING total={total:0} main[waitIn={T.WaitIn:0} upscale={T.Upscale:0} interp={T.Interp:0} waitOut={T.WaitOut:0} pool={T.Pool:0} copy={T.Copy:0}] reader[read={T.Read:0} pool={T.ReaderPool:0} add={T.ReaderAdd:0}] writer[write={T.Write:0} wait={T.WriterWait:0}] cpu[own={own:0} decoder={decoder.TotalProcessorTime.TotalMilliseconds:0} encoder={encoder.TotalProcessorTime.TotalMilliseconds:0}] frames={frames} queue={QueueCapacity}"));
            }
""")
s = swap(s,
"""                byte[] buffer = pools.Take(frameBytes, session.Token);
                int got = ReadUpTo(stdout, buffer, frameBytes);""",
"""                long t1 = T.Now();
                byte[] buffer = pools.Take(frameBytes, session.Token);
                T.ReaderPool += T.Since(t1);
                long t2 = T.Now();
                int got = ReadUpTo(stdout, buffer, frameBytes);
                T.Read += T.Since(t2);""")
s = swap(s,
"""                full.Add(buffer, session.Token);
            }
        }""",
"""                long t3 = T.Now();
                full.Add(buffer, session.Token);
                T.ReaderAdd += T.Since(t3);
            }
        }""")
s = swap(s,
"""            foreach (byte[] buffer in full.GetConsumingEnumerable(session.Token))
            {
                stream.Write(buffer, 0, frameBytes);
                pools.Give(buffer);
            }""",
"""            while (true)
            {
                long t1 = T.Now();
                if (!full.TryTake(out byte[]? buffer, Timeout.Infinite, session.Token)) break;
                T.WriterWait += T.Since(t1);
                long t2 = T.Now();
                stream.Write(buffer, 0, frameBytes);
                T.Write += T.Since(t2);
                pools.Give(buffer);
            }""")
open(p, "w", encoding="utf-8", newline="").write(s.replace("\n", nl))
print("ok")
