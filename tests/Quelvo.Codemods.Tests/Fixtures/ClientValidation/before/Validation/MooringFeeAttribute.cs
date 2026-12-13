using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Web.Mvc;

namespace Harbour.Validation
{
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class MooringFeeAttribute : ValidationAttribute, IClientValidatable
    {
        public MooringFeeAttribute(int ceiling)
        {
            Ceiling = ceiling;
        }

        public int Ceiling { get; }

        public string Currency { get; set; } = "EUR";

        public override bool IsValid(object value) => value is decimal fee && fee <= Ceiling;

        public IEnumerable<ModelClientValidationRule> GetClientValidationRules(ModelMetadata metadata, ControllerContext context)
        {
            yield return new ModelClientValidationRule
            {
                ValidationType = "mooringfee",
                ErrorMessage = FormatErrorMessage(metadata.GetDisplayName()),
                ValidationParameters = { { "ceiling", Ceiling }, { "currency", Currency.ToString() } },
            };
        }
    }
}
