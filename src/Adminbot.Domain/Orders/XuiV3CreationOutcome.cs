namespace Adminbot.Domain;

/// <summary>Durable creation boundary states; terminal rejection never grants another attempt for the same business key.</summary>
public enum XuiV3CreationOutcome
{
    /// <summary>Identity saved, but no POST authorized; exactly one atomic claimant may proceed.</summary>
    Reserved = 0,
    /// <summary>POST authorization committed; a crash even before socket send requires GET-only recovery.</summary>
    PostStarted = 1,
    /// <summary>Authoritative success or identity-safe read-back proves the account exists.</summary>
    Applied = 2,
    /// <summary>Definitive validation rejection; terminal for this key, a new explicit business event is required to retry.</summary>
    DefinitiveRejected = 3,
    /// <summary>Possible external effect, including unknown historical attempts; never retry POST by time expiry.</summary>
    Ambiguous = 4
}
