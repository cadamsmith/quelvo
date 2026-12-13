using System.IO;
using System.Runtime.Serialization.Formatters.Binary;

namespace Heron.Archive.Snapshots
{
    // Writes a nest survey as a snapshot file that the field tablets read back.
    public class SnapshotWriter
    {
        private readonly BinaryFormatter _formatter = new BinaryFormatter();

        public Stream Write(object survey)
        {
            var stream = new MemoryStream();
            _formatter.Serialize(stream, survey);
            stream.Seek(0, SeekOrigin.Begin);
            return stream;
        }

        public object Read(Stream stream)
        {
            stream.Seek(0, SeekOrigin.Begin);
            return _formatter.Deserialize(stream);
        }
    }
}
