using System.Web;
using Harbour.Tokens;

namespace Quayside.Web
{
    public class BoardingPass
    {
        private readonly HttpContextBase context;

        public BoardingPass(HttpContextBase context)
        {
            this.context = context;
        }

        public string Token(byte[] seat) => UrlToken.Encode(seat);

        // Not System.Web's: an app type with a method of the same name.
        public string Other(Codec codec, byte[] seat) => codec.UrlTokenEncode(seat);
    }
}
