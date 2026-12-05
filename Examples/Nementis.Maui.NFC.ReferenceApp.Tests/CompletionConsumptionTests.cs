using Xunit;

namespace Nementis.Maui.NFC.ReferenceApp.Tests;

/// <summary>Tests the examples' observer against the real production operation engine, not a second event-only executor.</summary>
public sealed class CompletionConsumptionTests {
  /// <summary>Retains the exact committed failed/uncertain result and correlation through both consumption styles.</summary>
  /// <returns>Completion of one execution and its one ordered notification.</returns>
  [Fact]
  public async Task EnginePublishesOriginalOutcomeWithoutSecondSubmission() {
    var observer = new CompletionObserver();
    var notifications = new List<NfcResult>();
    observer.Completed += (_, result) => notifications.Add(result);
    var engine = new NfcOperationExecutor(new NfcEventDispatcher(notification => {
      notification();
      return Task.CompletedTask;
    }), [observer]);
    var submissions = 0;
    var submitted = engine.Submit((context, _) => {
      submissions++;
      return Task.FromResult(NfcResult.Failure(context, new(NfcErrorCode.Cancelled, "test.cancelled"),
        new(NfcMutationDisposition.OutcomeUnknown, new(NfcVerificationState.Unavailable))));
    });
    var outcome = await submitted.Completion;
    Assert.Equal(1, submissions);
    Assert.Same(outcome, Assert.Single(notifications));
    Assert.Equal(submitted.Context.OperationId, outcome.Context.OperationId);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, outcome.Effects.Mutation);
    Assert.Equal(NfcVerificationState.Unavailable, outcome.Effects.Verification!.State);
  }
}
