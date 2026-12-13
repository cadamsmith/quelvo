using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Web.Mvc;
using Microsoft.AspNetCore.Mvc.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.Localization;
using System;
using System.Globalization;

namespace Harbour.Validation
{
    /// <summary>Client rules for <see cref="BerthCodeAttribute"/>.</summary>
    public class BerthCodeAttributeAdapter : AttributeAdapterBase<BerthCodeAttribute>
    {
        public BerthCodeAttributeAdapter(BerthCodeAttribute attribute, IStringLocalizer stringLocalizer)
            : base(attribute, stringLocalizer)
        {
        }

        /// <summary>A berth code is required and has the dock letter first.</summary>
        public override void AddValidation(ClientModelValidationContext context)
        {
            context.Attributes.TryAdd("data-val", "true");
            context.Attributes.TryAdd("data-val-required", GetErrorMessage(context));
            context.Attributes.TryAdd("data-val-regex", GetErrorMessage(context));
            context.Attributes.TryAdd("data-val-regex-pattern", Convert.ToString(Attribute.Pattern, CultureInfo.InvariantCulture));
        }

        /// <summary>The attribute's message with the display name, as MVC 5's ErrorMessage (ADR 0208).</summary>
        public override string GetErrorMessage(ModelValidationContextBase validationContext) =>
            GetErrorMessage(validationContext.ModelMetadata, validationContext.ModelMetadata.GetDisplayName());
    }
}
