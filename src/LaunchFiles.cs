using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Text;
using System.Threading;

namespace Shijian
{
    internal sealed class LaunchFiles : IDisposable
    {
        const int Capacity = 131072;
        readonly MemoryMappedFile memory;
        readonly EventWaitHandle ready,
            received;
        readonly Mutex writer;
        public WaitHandle Ready
        {
            get { return ready; }
        }

        public LaunchFiles(string name)
        {
            memory = MemoryMappedFile.CreateOrOpen(name + ".files", Capacity, MemoryMappedFileAccess.ReadWrite);
            ready = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".ready");
            received = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".received");
            writer = new Mutex(false, name + ".writer");
        }

        public static string[] Resolve(string[] args)
        {
            if (args.Length == 2 && args[0] == "--tool" && args[1].Length <= 120)
                return args;
            return args.Where(p => File.Exists(p) || Directory.Exists(p))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public void Send(string[] paths)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(String.Join("\0", paths));
            if (bytes.Length > Capacity - 4)
                throw new IOException("文件路径总长度过大，请分批拖入。");
            bool locked;
            try
            {
                locked = writer.WaitOne(6000);
            }
            catch (AbandonedMutexException)
            {
                locked = true;
            }
            if (!locked)
                throw new IOException("工具箱正在接收另一批文件，请稍后重试。");
            try
            {
                received.Reset();
                using (var view = memory.CreateViewAccessor())
                {
                    view.WriteArray(4, bytes, 0, bytes.Length);
                    view.Write(0, bytes.Length);
                }
                ready.Set();
                if (!received.WaitOne(8000))
                    throw new IOException("现有窗口暂时没有响应，请稍后重试。");
            }
            finally
            {
                writer.ReleaseMutex();
            }
        }

        public string[] Read()
        {
            try
            {
                using (var view = memory.CreateViewAccessor())
                {
                    int len = view.ReadInt32(0);
                    if (len <= 0 || len > Capacity - 4)
                        return new string[0];
                    byte[] bytes = new byte[len];
                    view.ReadArray(4, bytes, 0, len);
                    view.Write(0, 0);
                    view.WriteArray(4, new byte[len], 0, len);
                    return Encoding.UTF8.GetString(bytes).Split('\0');
                }
            }
            finally
            {
                received.Set();
            }
        }

        public void Dispose()
        {
            writer.Dispose();
            received.Dispose();
            ready.Dispose();
            memory.Dispose();
        }
    }
}
