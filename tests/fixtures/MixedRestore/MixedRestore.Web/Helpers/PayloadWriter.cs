using System.IO;
using System.Runtime.Serialization.Formatters.Binary;

namespace MixedRestore.Web.Helpers
{
    // Synthetic fixture: BinaryFormatter that writes and, in one method, reads.
    public class PayloadWriter
    {
        private readonly BinaryFormatter _formatter = new BinaryFormatter();

        public Stream Write(object value)
        {
            var stream = new MemoryStream();
            _formatter.Serialize(stream, value);
            return stream;
        }

        public object Read(Stream stream)
        {
            return _formatter.Deserialize(stream);
        }
    }
}
