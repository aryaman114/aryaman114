#region Using declarations
using System;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	public enum AlertKind
	{
		/// <summary>Risk halts, daily stops, evaluation passed.</summary>
		Halt,
		/// <summary>Leader or follower disconnects and reconnects, copier start and stop.</summary>
		Connection,
		/// <summary>Orders rejected on a follower.</summary>
		Reject,
		/// <summary>The window's Send test button.</summary>
		Test
	}

	/// <summary>
	/// Sends alerts to Telegram through a bot. Sending happens on its own thread, so trading is never
	/// delayed; messages that arrive close together are sent as one (40 accounts halting at once is one
	/// message, not 40), and Telegram's rate limit is respected.
	/// </summary>
	public sealed class TelegramNotifier
	{
		/// <summary>Telegram Bot API address. Only changed by tests.</summary>
		public static string ApiBase = "https://api.telegram.org";

		private const int MaxMessageLength	= 3800;	// Telegram allows 4096
		private const int BatchMilliseconds	= 1500;

		private readonly CopierSettings				settings;
		private readonly BlockingCollection<string>	queue		= new BlockingCollection<string>(1000);
		private readonly object						startLock	= new object();
		private Thread								thread;
		private volatile bool						testPending;

		/// <summary>Problems and confirmations for the copier log. Never contains the bot token.</summary>
		public event Action<string> Info;

		public TelegramNotifier(CopierSettings settings)
		{
			this.settings = settings;
		}

		public bool Wants(AlertKind kind)
		{
			if (!settings.TelegramEnabled)
				return false;
			switch (kind)
			{
				case AlertKind.Halt:		return settings.TelegramHalts;
				case AlertKind.Connection:	return settings.TelegramDisconnects;
				case AlertKind.Reject:		return settings.TelegramRejects;
				default:					return true;
			}
		}

		/// <summary>Queues an alert if that kind is switched on. Returns at once.</summary>
		public void Notify(AlertKind kind, string text)
		{
			if (Wants(kind))
				Enqueue(text);
		}

		/// <summary>Sends a test message whether or not alerts are switched on.</summary>
		public void SendTest()
		{
			testPending = true;
			Enqueue("Test message: Telegram alerts are working.");
		}

		/// <summary>Stops the sending thread (NinjaTrader is closing or recompiling).</summary>
		public void Shutdown()
		{
			queue.CompleteAdding();
		}

		private void Enqueue(string text)
		{
			lock (startLock)
			{
				if (queue.IsAddingCompleted)
					return;
				if (thread == null)
				{
					thread = new Thread(SendLoop) { IsBackground = true, Name = "PropCopyTrader Telegram" };
					thread.Start();
				}
			}
			// If Telegram is unreachable for a long time the queue fills up; drop rather than ever block trading.
			queue.TryAdd(DateTime.Now.ToString("HH:mm:ss") + "  " + text);
		}

		private void SendLoop()
		{
			try
			{
				string carry = null;	// a message that did not fit in the previous batch
				while (true)
				{
					string first = carry;
					carry = null;
					if (first == null && !queue.TryTake(out first, Timeout.Infinite))
						break;	// shut down and nothing left

					StringBuilder batch	= new StringBuilder(Fit(first));
					DateTime until		= DateTime.UtcNow.AddMilliseconds(BatchMilliseconds);
					string next;
					while (queue.TryTake(out next, Math.Max(0, (int)(until - DateTime.UtcNow).TotalMilliseconds)))
					{
						if (batch.Length + 1 + next.Length > MaxMessageLength)
						{
							carry = next;	// never cut a message off: send it in the next batch
							break;
						}
						batch.Append('\n').Append(next);
					}
					Send(batch.ToString());
				}
			}
			catch (Exception ex)
			{
				RaiseInfo("Telegram alerts stopped after an error: " + ex.Message);
			}
		}

		/// <summary>Only a single alert longer than Telegram allows is shortened.</summary>
		private static string Fit(string text)
		{
			return text.Length <= MaxMessageLength ? text : text.Substring(0, MaxMessageLength) + "...";
		}

		private void Send(string text)
		{
			string token	= (settings.TelegramBotToken ?? string.Empty).Trim();
			string chatId	= (settings.TelegramChatId ?? string.Empty).Trim();
			if (token.Length == 0 || chatId.Length == 0)
			{
				RaiseInfo("Telegram: enter the bot token and chat ID to receive alerts.");
				testPending = false;
				return;
			}

			try
			{
				ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
			}
			catch (NotSupportedException)
			{
			}

			NameValueCollection values = new NameValueCollection();
			values.Add("chat_id", chatId);
			values.Add("text", "Prop Copy Trader\n" + text);
			values.Add("disable_web_page_preview", "true");
			string url = ApiBase.TrimEnd('/') + "/bot" + token + "/sendMessage";

			for (int attempt = 1; attempt <= 4; attempt++)
			{
				try
				{
					using (WebClient client = new WebClient())
					{
						client.Encoding = Encoding.UTF8;
						client.UploadValues(url, "POST", values);
					}
					if (testPending)
					{
						testPending = false;
						RaiseInfo("Telegram test message sent.");
					}
					return;
				}
				catch (WebException ex)
				{
					HttpWebResponse response	= ex.Response as HttpWebResponse;
					int status					= response != null ? (int)response.StatusCode : 0;
					string body					= ReadBody(response);

					if (status == 429)
					{
						// Rate limited: wait as long as Telegram asks, then try again.
						Match wait = Regex.Match(body, "\"retry_after\"\\s*:\\s*(\\d+)");
						Thread.Sleep(1000 * Math.Min(60, wait.Success ? int.Parse(wait.Groups[1].Value) : 5));
						continue;
					}
					if (status >= 400 && status < 500)
					{
						// Wrong token, wrong chat ID, or the bot was never messaged: retrying will not help.
						Match description = Regex.Match(body, "\"description\"\\s*:\\s*\"([^\"]*)\"");
						RaiseInfo("Telegram refused the alert (" + status + (description.Success ? ": " + description.Groups[1].Value : string.Empty)
							+ "). Check the bot token and chat ID, and that you have sent the bot a message.");
						testPending = false;
						return;
					}
					if (attempt == 4)
					{
						RaiseInfo("Telegram alert could not be sent: " + Clean(ex.Message, token));
						testPending = false;
						return;
					}
					Thread.Sleep(2000 * attempt);	// network trouble: back off and retry
				}
				catch (Exception ex)
				{
					RaiseInfo("Telegram alert could not be sent: " + Clean(ex.Message, token));
					testPending = false;
					return;
				}
			}
		}

		private static string ReadBody(HttpWebResponse response)
		{
			if (response == null)
				return string.Empty;
			try
			{
				using (Stream stream = response.GetResponseStream())
				using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
					return reader.ReadToEnd();
			}
			catch
			{
				return string.Empty;
			}
		}

		/// <summary>Makes sure the bot token never ends up in a log.</summary>
		private static string Clean(string message, string token)
		{
			return string.IsNullOrEmpty(token) || message == null ? message : message.Replace(token, "<token>");
		}

		private void RaiseInfo(string message)
		{
			Action<string> handler = Info;
			if (handler != null)
			{
				try
				{
					handler(message);
				}
				catch
				{
				}
			}
		}
	}
}
