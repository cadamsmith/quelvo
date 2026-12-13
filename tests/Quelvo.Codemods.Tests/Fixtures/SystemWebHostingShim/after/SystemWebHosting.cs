#nullable disable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Quay.Jobs.SystemWebHosting
{
    /// <summary>Was System.Web.Hosting.IRegisteredObject (ADR 0211): an object HostingEnvironment stops at shutdown.</summary>
    public interface IRegisteredObject
    {
        void Stop(bool immediate);
    }

    /// <summary>
    /// Was System.Web.Hosting.HostingEnvironment's registered objects and background work (ADR 0211). At shutdown,
    /// as under IIS: Stop(false) on every registered object, a wait of up to ShutdownTimeout while any stay registered,
    /// then Stop(true) on the rest. Background work sees its token cancelled and is waited for. Every project's
    /// copy keeps its objects in one registry, so call Configure once, in Program.cs:
    /// global::Quay.Jobs.SystemWebHosting.HostingEnvironment.Configure(app.Lifetime.ApplicationStopping, app.Lifetime.StopApplication);
    /// </summary>
    public static class HostingEnvironment
    {
        private const string ObjectsKey = "SystemWebHosting.Objects";
        private const string StoppingKey = "SystemWebHosting.Stopping";
        private const string StopApplicationKey = "SystemWebHosting.StopApplication";

        /// <summary>How long shutdown waits for objects to unregister: ASP.NET Core's 30 seconds by default (IIS waited 90).</summary>
        public static TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(30);

        private static ConcurrentDictionary<object, Action<bool>> Objects =>
            Shared(ObjectsKey, () => new ConcurrentDictionary<object, Action<bool>>(ReferenceEqualityComparer.Instance));

        private static CancellationTokenSource Stopping => Shared(StoppingKey, () => new CancellationTokenSource());

        /// <summary>Stops registered objects and background work when the app stops. Later calls do nothing.</summary>
        public static void Configure(CancellationToken applicationStopping, Action stopApplication)
        {
            if (stopApplication == null)
            {
                throw new ArgumentNullException(nameof(stopApplication));
            }

            lock (AppDomain.CurrentDomain)
            {
                if (AppDomain.CurrentDomain.GetData(StopApplicationKey) != null)
                {
                    return;
                }

                AppDomain.CurrentDomain.SetData(StopApplicationKey, stopApplication);
            }

            applicationStopping.Register(StopAll);
        }

        public static void RegisterObject(IRegisteredObject obj)
        {
            if (obj == null)
            {
                throw new ArgumentNullException(nameof(obj));
            }

            Objects[obj] = obj.Stop;
        }

        public static void UnregisterObject(IRegisteredObject obj)
        {
            if (obj == null)
            {
                throw new ArgumentNullException(nameof(obj));
            }

            Objects.TryRemove(obj, out _);
        }

        public static void QueueBackgroundWorkItem(Action<CancellationToken> workItem)
        {
            if (workItem == null)
            {
                throw new ArgumentNullException(nameof(workItem));
            }

            QueueBackgroundWorkItem(token =>
            {
                workItem(token);
                return Task.CompletedTask;
            });
        }

        /// <summary>Runs the work on the thread pool. As under IIS, work queued once shutdown has begun is dropped.</summary>
        public static void QueueBackgroundWorkItem(Func<CancellationToken, Task> workItem)
        {
            if (workItem == null)
            {
                throw new ArgumentNullException(nameof(workItem));
            }

            var stopping = Stopping;
            if (stopping.IsCancellationRequested)
            {
                return;
            }

            var key = new object();
            var objects = Objects;
            objects[key] = immediate =>
            {
                if (immediate)
                {
                    objects.TryRemove(key, out _);
                }
            };
            Task.Run(async () =>
            {
                try
                {
                    await workItem(stopping.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // IIS reported what a work item threw and kept the app running.
                    Trace.TraceError(ex.ToString());
                }
                finally
                {
                    objects.TryRemove(key, out _);
                }
            });
        }

        /// <summary>Was a recycle: asks the app to stop. Does nothing before Configure.</summary>
        public static void InitiateShutdown()
        {
            (AppDomain.CurrentDomain.GetData(StopApplicationKey) as Action)?.Invoke();
        }

        private static void StopAll()
        {
            Stopping.Cancel();
            var objects = Objects;
            foreach (var stop in objects.ToArray())
            {
                Stop(stop.Value, false);
            }

            var deadline = DateTime.UtcNow + ShutdownTimeout;
            while (!objects.IsEmpty && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(100);
            }

            foreach (var stop in objects.ToArray())
            {
                Stop(stop.Value, true);
                objects.TryRemove(stop.Key, out _);
            }
        }

        private static void Stop(Action<bool> stop, bool immediate)
        {
            try
            {
                stop(immediate);
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
            }
        }

        private static T Shared<T>(string key, Func<T> create)
            where T : class
        {
            if (AppDomain.CurrentDomain.GetData(key) is T value)
            {
                return value;
            }

            lock (AppDomain.CurrentDomain)
            {
                value = AppDomain.CurrentDomain.GetData(key) as T;
                if (value == null)
                {
                    value = create();
                    AppDomain.CurrentDomain.SetData(key, value);
                }

                return value;
            }
        }
    }
}
