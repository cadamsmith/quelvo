using System.Threading.Tasks;

namespace Quay.Jobs.Services
{
    public class ManifestMailer
    {
        public void SendLater(string vessel)
        {
            global::Quay.Jobs.SystemWebHosting.HostingEnvironment.QueueBackgroundWorkItem(async token =>
            {
                await Task.Delay(100, token);
            });
        }
    }
}
