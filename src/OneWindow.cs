using System;
using System.Threading;
using System.Windows.Forms;

namespace Shijian
{
    internal static class OneWindow
    {
        public static void Run(string[] args)
        {
            const string id = @"Local\Shijian.Workbench.20A9669D";
            var paths = LaunchFiles.Resolve(args);
            using (var mutex = new Mutex(false, id))
            using (var mailbox = new LaunchFiles(id))
            {
                bool acquired;
                try
                {
                    acquired = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }
                if (!acquired)
                {
                    try
                    {
                        mailbox.Send(paths);
                    }
                    catch (Exception err)
                    {
                        UI.Error(err);
                    }
                    return;
                }
                try
                {
                    try
                    {
                        RecordBackup.Recover(LocalRecordFile.DirectoryPath);
                    }
                    catch (Exception ex)
                    {
                        UI.Error(
                            new InvalidOperationException(
                                "个人记录恢复中断，请检查 " + LocalRecordFile.DirectoryPath + "。" + ex.Message
                            )
                        );
                        return;
                    }
                    using (var window = new MainWindow())
                    {
                        var handle = window.Handle;
                        window.Shown += (s, e) =>
                        {
                            if (paths.Length > 0)
                                window.BeginInvoke((Action)(() => window.OpenLaunch(paths)));
                        };
                        var wake = ThreadPool.RegisterWaitForSingleObject(
                            mailbox.Ready,
                            (s, expired) =>
                            {
                                try
                                {
                                    var incoming = mailbox.Read();
                                    window.BeginInvoke((Action)(() => window.OpenLaunch(incoming)));
                                }
                                catch (InvalidOperationException) { }
                            },
                            null,
                            Timeout.Infinite,
                            false
                        );
                        try
                        {
                            Application.Run(window);
                        }
                        finally
                        {
                            using (var drained = new ManualResetEvent(false))
                            {
                                if (wake.Unregister(drained))
                                    drained.WaitOne();
                            }
                        }
                    }
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }
        }
    }
}
