using System.ComponentModel.DataAnnotations;

namespace Harbour.Validation
{
    public sealed class BerthCodeAttribute : ValidationAttribute
    {
        public string Pattern => "^[A-H][0-9]{2}$";
    }

    public sealed class TideWindowAttribute : ValidationAttribute
    {
    }
}
