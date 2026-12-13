// Prop Copy Trader for NinjaTrader 8 - Telegram alerts via the Bot API (sendMessage).

#region Using declarations
using System;
using System.Collections.Specialized;
using System.Net;
using System.Text;
using System.Threading.Tasks;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	public static class TelegramNotifier
	{
		/// <summary>
		/// Sends a plain-text message on a background task so the copy engine is never delayed by the network.
		/// onResult receives null on success, or an error text (never containing the bot token).
		/// </summary>
		public static void Send(string botToken, string chatId, string text, Action<string> onResult)
		{
			botToken = (botToken ?? string.Empty).Trim();
			chatId = (chatId ?? string.Empty).Trim();
			if (botToken.Length == 0 || chatId.Length == 0)
			{
				if (onResult != null)
					onResult("Telegram bot token or chat ID is empty.");
				return;
			}

			Task.Run(() =>
			{
				string error = null;
				try
				{
					ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
					using (WebClient client = new WebClient())
					{
						client.Encoding = Encoding.UTF8;
						NameValueCollection form = new NameValueCollection
						{
							{ "chat_id", chatId },
							{ "text", text },
							{ "disable_web_page_preview", "true" }
						};
						client.UploadValues("https://api.telegram.org/bot" + botToken + "/sendMessage", "POST", form);
					}
				}
				catch (WebException ex)
				{
					HttpWebResponse response = ex.Response as HttpWebResponse;
					error = response != null
						? "Telegram replied " + (int)response.StatusCode + " " + response.StatusDescription + " (check token and chat ID)"
						: "Telegram unreachable: " + ex.Status;
				}
				catch (Exception ex)
				{
					error = "Telegram error: " + ex.GetType().Name;
				}

				if (onResult != null)
					onResult(error);
			});
		}
	}
}
