namespace Adminbot.Domain;

/// <summary>Global commercial service families; individual catalog prices and storefront settings cannot override them.</summary>
/// <remarks>
/// Used across catalog classification, commercial availability switches, and Telegram customer presentation so
/// owned and tenant flows classify metered normal, national, and fair-usage unlimited offerings identically.
/// </remarks>
public enum ServiceSalesCategory
{
    /// <summary>Normal metered Internet services.</summary>
    Normal,

    /// <summary>National metered Internet services.</summary>
    National,

    /// <summary>All unlimited fair-usage plans.</summary>
    Unlimited
}
