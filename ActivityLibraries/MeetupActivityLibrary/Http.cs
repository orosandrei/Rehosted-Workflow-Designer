using System.Net.Http;

namespace MeetupWfIntro.MeetupActivityLibrary
{
    static class Http
    {
        /// <summary>
        /// One client for all activities: creating one per request would exhaust the sockets.
        /// </summary>
        public static readonly HttpClient Client = CreateClient();

        static HttpClient CreateClient()
        {
            var client = new HttpClient();
            // Some APIs reject requests that do not name a client.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RehostedWorkflowDesigner/2.0");
            return client;
        }
    }
}
