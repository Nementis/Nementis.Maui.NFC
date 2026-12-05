using CommunityToolkit.Mvvm.ComponentModel;

namespace Nementis.Maui.NFC.ReferenceApp.Models;

/// <summary>Describes a user-editable command argument without supplying credentials or native commands.</summary>
public sealed class OperationInput : ObservableObject {
  /// <summary>Retains the editable input until a prepared request copies it.</summary>
  private string _value = "";

  /// <summary>Creates an initially empty input.</summary>
  /// <param name="name">The unique request argument key and displayed label.</param>
  /// <param name="hint">The exact accepted format, units and bounds.</param>
  /// <param name="isSecret">Whether the input must be masked and cleared after preparation.</param>
  public OperationInput(string name, string hint, bool isSecret = false) {
    Name = name;
    Hint = hint;
    IsSecret = isSecret;
  }

  /// <summary>Gets the stable argument name.</summary>
  public string Name { get; }
  /// <summary>Gets the format and safety guidance displayed beside this argument.</summary>
  public string Hint { get; }
  /// <summary>Gets whether presentation must mask this value.</summary>
  public bool IsSecret { get; }
  /// <summary>Gets or sets the user-supplied value; no key, address or command is guessed.</summary>
  public string Value { get => _value; set => SetProperty(ref _value, value); }
}

/// <summary>Defines one independently selectable workflow and its pre-presentation validation.</summary>
/// <param name="Id">The stable identifier used by coverage documentation and tests.</param>
/// <param name="Title">The displayed operation name.</param>
/// <param name="RequiresTag">Whether a live discovery is required, rather than only adapter diagnostics.</param>
/// <param name="Inputs">The editable parameters, copied when preparing the workflow.</param>
/// <param name="Prepare">Validates input and captures immutable operation arguments before consent or native presentation.</param>
public sealed record OperationDefinition(string Id, string Title, bool RequiresTag, OperationInput[] Inputs,
  Func<IReadOnlyDictionary<string, string>, PreparedOperation> Prepare);

/// <summary>Owns validated arguments for one explicit submission; it never stores a discovered tag.</summary>
/// <param name="Warning">The consent text for mutating/irreversible work, or null for a read-only request.</param>
/// <param name="Execute">Executes once on the selected discovery and reports original results plus optional response data.</param>
/// <param name="ClearSecrets">Clears retained credential buffers after execution or abandoned consent/startup.</param>
/// <remarks>All leases acquired by Execute must be asynchronously released before its task completes.</remarks>
public sealed record PreparedOperation(string? Warning,
  Func<INfcTag?, Action<NfcResult, string?>, CancellationToken, Task> Execute,
  Action? ClearSecrets = null) : IDisposable {
  /// <summary>Clears any captured credential buffer, including when a prepared request is never executed.</summary>
  public void Dispose() => ClearSecrets?.Invoke();
}
