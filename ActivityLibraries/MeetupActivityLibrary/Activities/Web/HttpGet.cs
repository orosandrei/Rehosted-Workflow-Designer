using System.Activities;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace MeetupWfIntro.MeetupActivityLibrary.Web
{
    /// <summary>
    /// Custom Activity that downloads the contents of a URL as text
    /// </summary>
    [Description("Downloads the contents of a URL as text.")]
    public sealed class HttpGet : AsyncTaskCodeActivity<string>
    {
        /// <summary>
        /// Address to download
        /// </summary>
        [RequiredArgument]
        public InArgument<string> Url { get; set; }

        public HttpGet()
        {
            DisplayName = "HTTP GET";
        }

        /// <summary>
        /// Fails when the server does not answer with a success status. Stopping the workflow cancels the download.
        /// </summary>
        protected override Task<string> ExecuteAsync(AsyncCodeActivityContext context, CancellationToken cancellationToken)
        {
            return Http.Client.GetStringAsync(Url.Get(context), cancellationToken);
        }
    }
}
