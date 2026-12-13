using System;

namespace Quay.Web.Models
{
    public class CrewModel
    {
        public string Vessel { get; set; }
        public SailorModel[] AllSailors { get; set; }
        public SailorModel[] Sailors { get; set; }
        public Guid[] PostedSelectedSailors { get; set; }
    }

    public class SailorModel
    {
        public Guid Id { get; set; }
        public string DisplayName { get; set; }
    }
}
