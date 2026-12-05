namespace Nementis.Maui.NFC.ReferenceApp.Services;

/// <summary>Separates explicit user consent from both NFC operations and the testable view model.</summary>
public interface IUserInteraction {
  /// <summary>Requests consent before acquiring native presentation or mutating a selected discovery.</summary>
  /// <param name="warning">The complete effect and irreversible-action warning.</param>
  /// <returns>True only when the user explicitly accepts the prepared operation.</returns>
  Task<bool> ConfirmAsync(string warning);
}
