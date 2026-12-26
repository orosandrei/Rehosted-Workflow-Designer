using System;
using System.Activities;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Nodes;

namespace MeetupWfIntro.MeetupActivityLibrary.MeetupAPI
{
    /// <summary>
    /// Custom Activity that retrieves the Member Names and Count for a specified Meetup.Com Event
    /// </summary>
    /// <remarks>
    /// Written for version 2 of the Meetup API with API keys, which Meetup no longer offers. Kept as an
    /// example of a custom activity with several outputs.
    /// </remarks>
    [Description("Example for an API that Meetup no longer offers.")]
    [System.ComponentModel.DisplayName("Get RSVP Members")]
    public class GetRSVPmembers : CodeActivity
    {
        #region Arguments
        /// <summary>
        /// Meetup.Com API Key
        /// </summary>
        [RequiredArgument]
        public InArgument<string> ApiKey { get; set; }

        /// <summary>
        /// ID of the Meetup.Com event
        /// </summary>
        [RequiredArgument]
        public InArgument<string> EventID { get; set; }

        /// <summary>
        /// Total Number of Members of the specified Meetup Group
        /// </summary>
        public OutArgument<Int32> MembersCount { get; set; }

        /// <summary>
        /// Member Names of the specified Meetup Group
        /// </summary>
        public OutArgument<Collection<String>> MembersNames { get; set; }
        
        /// <summary>
        /// Raw response from the Meetup REST API
        /// </summary>
        public OutArgument<string> RawResponse { get; set; }
        #endregion

        /// <summary>
        /// Constructor
        /// </summary>
        public GetRSVPmembers()
            : base()
        {
            EventID = "186254642";
        }

        /// <summary>
        /// Execution Logic
        /// </summary>
        protected override void Execute(CodeActivityContext context)
        {
            MembersCount.Set(context, 0);
            MembersNames.Set(context, new Collection<String>() { });

            string host = "https://api.meetup.com/2/rsvps?event_id={0}&sign=true&key={1}";
            string url = String.Format(host, EventID.Get(context), ApiKey.Get(context));
            string response = Http.Client.GetStringAsync(url).GetAwaiter().GetResult();

            RawResponse.Set(context, response);

            var names = new Collection<String>() { };

            JsonArray results = JsonNode.Parse(response)["results"].AsArray();

            foreach (var item in results)
            {
                names.Add(item["member"]["name"].ToString());
            }

            MembersCount.Set(context, results.Count);
            MembersNames.Set(context, names);
        }
    }
}
