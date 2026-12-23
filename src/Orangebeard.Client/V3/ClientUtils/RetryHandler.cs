using Polly;
using Polly.Retry;
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Orangebeard.Client.V3.ClientUtils.Logging;

namespace Orangebeard.Client.V3.ClientUtils
{
    internal class RetrySettings
    {
        /// <summary>Maximum time to wait for the answer to one attempt.</summary>
        public TimeSpan RequestTimeout { get; }

        /// <summary>Wait before the first retry; doubles for every following one.</summary>
        public TimeSpan RetryDelay { get; }

        public RetrySettings(TimeSpan requestTimeout, TimeSpan retryDelay)
        {
            RequestTimeout = requestTimeout;
            RetryDelay = retryDelay;
        }

        public static readonly RetrySettings Default =
            new RetrySettings(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2));
    }

    /// <summary>Orangebeard has not been answering for a while, so the request was not sent.</summary>
    internal class ReportingStoppedException : Exception
    {
        public ReportingStoppedException() : base("Reporting is stopped: Orangebeard does not answer")
        {
        }
    }

    /// <summary>A POST without an answer may have been processed: sending it again could report it twice.</summary>
    internal class UnansweredPostException : Exception
    {
        public UnansweredPostException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// Retries failed requests and limits the time that each attempt takes. Requests fail at once after at least
    /// <see cref="MaxFailuresInARow"/> attempts in a row got no usable answer, for at least twice the request timeout. A
    /// short outage only costs the results of that moment.
    /// </summary>
    internal class RetryHandler : DelegatingHandler
    {
        private const int MaxFailuresInARow = 4;

        /// <summary>Sending the file counts, so an attachment gets this many times the time of other requests.</summary>
        private const int AttachmentTimeoutFactor = 4;

        private const int MaxConcurrentRequests = 50;

        private static readonly ILogger Logger = LogManager.Instance.GetLogger<RetryHandler>();
        private readonly AsyncRetryPolicy _retryPolicy;
        private readonly RetrySettings _settings;

        /// <summary>Requests wait here and not for a connection, because that wait would count as time without an answer.</summary>
        private readonly SemaphoreSlim _slots = new SemaphoreSlim(MaxConcurrentRequests);

        private readonly object _lock = new object();
        private int _failuresInARow;
        private DateTime _firstFailure;
        private volatile bool _stopped;

        public RetryHandler(HttpMessageHandler innerHandler, RetrySettings settings, int maxRetries = 4)
            : base(innerHandler)
        {
            _settings = settings;
            _retryPolicy = Policy
                .Handle<Exception>(e => !(e is ReportingStoppedException) && !(e is UnansweredPostException))
                .WaitAndRetryAsync(maxRetries, retryAttempt =>
                {
                    Logger.Warn($"[ORANGEBEARD] Retry attempt {retryAttempt}/{maxRetries}");
                    return TimeSpan.FromTicks(_settings.RetryDelay.Ticks << (retryAttempt - 1));
                });
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return await _retryPolicy.ExecuteAsync(async () =>
            {
                await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (_stopped) throw new ReportingStoppedException();
                    return await SendOnce(request, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _slots.Release();
                }
            }).ConfigureAwait(false);
        }

        private async Task<HttpResponseMessage> SendOnce(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response;
            try
            {
                response = await Exchange(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                Failed();
                throw;
            }

            var status = (int)response.StatusCode;
            if (status >= 500 || status == 408 || status == 429)
            {
                Failed();
            }
            else
            {
                Answered();
            }

            response.EnsureSuccessStatusCode();
            return response;
        }

        private async Task<HttpResponseMessage> Exchange(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var timeout = request.Content is MultipartFormDataContent
                ? TimeSpan.FromTicks(_settings.RequestTimeout.Ticks * AttachmentTimeoutFactor)
                : _settings.RequestTimeout;

            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                var exchange = SendAndReadBody(request, deadline.Token);
                var expired = Task.Delay(timeout, deadline.Token);
                var answered = await Task.WhenAny(exchange, expired).ConfigureAwait(false) == exchange;
                deadline.Cancel(); // ends the request, or the wait
                if (answered) return await exchange.ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var message = $"No answer from Orangebeard within {timeout.TotalSeconds} seconds";
            if (request.Method == HttpMethod.Post) throw new UnansweredPostException(message);
            throw new TimeoutException(message);
        }

        private async Task<HttpResponseMessage> SendAndReadBody(HttpRequestMessage request, CancellationToken deadline)
        {
            var response = await base.SendAsync(request, deadline).ConfigureAwait(false);
            // Reading cannot be cancelled on every platform; disposing the response ends it
            using (deadline.Register(response.Dispose))
            {
                await response.Content.LoadIntoBufferAsync().ConfigureAwait(false);
            }

            return response;
        }

        private void Answered()
        {
            lock (_lock)
            {
                _failuresInARow = 0;
            }
        }

        private void Failed()
        {
            lock (_lock)
            {
                if (_failuresInARow++ == 0)
                {
                    _firstFailure = DateTime.UtcNow;
                }

                if (_stopped || _failuresInARow < MaxFailuresInARow ||
                    DateTime.UtcNow - _firstFailure < _settings.RequestTimeout + _settings.RequestTimeout) return;
                _stopped = true;
            }

            Logger.Error("[ORANGEBEARD] Orangebeard does not answer. Reporting is stopped.");
        }
    }
}
