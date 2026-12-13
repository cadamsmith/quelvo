using System.Collections.Generic;
using System.Web.Mvc;

namespace Harbour.Validation
{
    public class TideWindowAttributeAdapter : DataAnnotationsModelValidator<TideWindowAttribute>
    {
        public TideWindowAttributeAdapter(ModelMetadata metadata, ControllerContext context, TideWindowAttribute attribute)
            : base(metadata, context, attribute)
        {
        }

        public override IEnumerable<ModelClientValidationRule> GetClientValidationRules()
        {
            return null;
            // Checked on the server only: the tide table isn't sent to the browser.
        }
    }
}
