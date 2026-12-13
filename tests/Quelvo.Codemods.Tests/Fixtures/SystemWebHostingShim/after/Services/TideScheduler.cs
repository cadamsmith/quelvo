using System;
using System.Threading;
using Quay.Jobs.SystemWebHosting;

namespace Quay.Jobs.Services
{
    public class TideScheduler : IRegisteredObject, IDisposable
    {
        private readonly Timer _timer;

        public TideScheduler()
        {
            _timer = new Timer(_ => Poll(), null, TimeSpan.Zero, TimeSpan.FromMinutes(5));
            HostingEnvironment.RegisterObject(this);
        }

        private void Poll()
        {
        }

        void IRegisteredObject.Stop(bool immediate)
        {
            Dispose();
            HostingEnvironment.UnregisterObject(this);
        }

        public void Dispose() => _timer.Dispose();
    }
}
