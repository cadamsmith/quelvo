using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Web.Mvc;

namespace Harbour.Validation
{
    /// <summary>Client rules for <see cref="BerthCodeAttribute"/>.</summary>
    public class BerthCodeAttributeAdapter : DataAnnotationsModelValidator<BerthCodeAttribute>
    {
        public BerthCodeAttributeAdapter(ModelMetadata metadata, ControllerContext context, BerthCodeAttribute attribute)
            : base(metadata, context, attribute)
        {
        }

        /// <summary>A berth code is required and has the dock letter first.</summary>
        public override IEnumerable<ModelClientValidationRule> GetClientValidationRules()
        {
            return new[]
            {
                new ModelClientValidationRequiredRule(ErrorMessage),
                new ModelClientValidationRegexRule(ErrorMessage, Attribute.Pattern),
            };
        }
    }
}
