using System;
using System.Activities.Tracking;

namespace RehostedWorkflowDesigner.Helpers
{
    /// <summary>
    /// Workflow Tracking Participant - Custom Implementation
    /// </summary>
    class CustomTrackingParticipant : TrackingParticipant
    {
        /// <summary>
        /// Raised for every activity state change, on the thread that runs the workflow
        /// </summary>
        public event Action<string> Tracked;

        protected override void Track(TrackingRecord trackRecord, TimeSpan timeout)
        {
            if (trackRecord is ActivityStateRecord recordEntry)
            {
                Tracked?.Invoke(String.Format("[{0}] [{1}] [{2}]", recordEntry.EventTime.ToLocalTime(), recordEntry.Activity.Name, recordEntry.State));
            }
        }
    }
}
