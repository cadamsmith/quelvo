using System;

namespace Heron.Archive.Snapshots
{
    [Serializable]
    public class NestSurvey
    {
        public string Colony { get; set; }

        public int Nests { get; set; }
    }
}
