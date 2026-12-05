namespace Nementis.Maui.NFC.ReferenceApp.Services;

/// <summary>Displays explicit operation consent on the currently visible Shell before native NFC presentation.</summary>
public sealed class ShellInteraction : IUserInteraction {
  /// <summary>Retains only this DI scope's Shell, never the global last-active window.</summary>
  private Page? _owner;

  /// <summary>Binds consent to the same window that owns the requesting view model.</summary>
  /// <param name="owner">The scope-local Shell page.</param>
  /// <exception cref="ArgumentNullException">The owner is null.</exception>
  /// <exception cref="InvalidOperationException">Another window already bound this consent boundary.</exception>
  public void Attach(Page owner) {
    ArgumentNullException.ThrowIfNull(owner);
    if (_owner is not null && !ReferenceEquals(_owner, owner))
      throw new InvalidOperationException("Consent cannot move between window owners.");
    _owner = owner;
  }

  /// <inheritdoc />
  public Task<bool> ConfirmAsync(string warning) =>
    (_owner ?? throw new InvalidOperationException("Bind the window before requesting consent."))
      .DisplayAlertAsync("Confirm prepared operation", warning, "Run once", "Cancel");
}
