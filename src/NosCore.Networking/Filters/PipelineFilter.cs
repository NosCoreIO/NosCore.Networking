//  __  _  __    __   ___ __  ___ ___
// |  \| |/__\ /' _/ / _//__\| _ \ __|
// | | ' | \/ |`._`.| \_| \/ | v / _|
// |_|\__|\__/ |___/ \__/\__/|_|_\___|
// -----------------------------------

using NosCore.Networking.Encoding;
using NosCore.Networking.Encoding.Filter;
using NosCore.Networking.SessionRef;
using SuperSocket.ProtoBase;
using SuperSocket.Server.Abstractions;
using SuperSocket.Server.Abstractions.Session;
using System;
using System.Buffers;
using System.Collections.Generic;

namespace NosCore.Networking.Filters
{
    public class PipelineFilter : IPipelineFilter<NosPackageInfo>
    {
        private readonly IDecoder _decoder;
        private readonly ISessionRefHolder _sessionRefHolder;
        private readonly IEnumerable<IRequestFilter> _requestFilters;
        private readonly bool _useDelimiter;

        public IPackageDecoder<NosPackageInfo>? Decoder { get; set; }
        public IPipelineFilter<NosPackageInfo>? NextFilter { get; private set; }
        public object? Context { get; set; }

        public PipelineFilter(
            IDecoder decoder,
            ISessionRefHolder sessionRefHolder,
            IEnumerable<IRequestFilter> requestFilters,
            bool useDelimiter)
        {
            _decoder = decoder;
            _sessionRefHolder = sessionRefHolder;
            _requestFilters = requestFilters;
            _useDelimiter = useDelimiter;
        }

        // SuperSocket declares the package non-null but reads null as "no complete frame yet".
#pragma warning disable CS8603
        public NosPackageInfo Filter(ref SequenceReader<byte> reader)
        {
            // A session that closes while its last bytes are read loses its id.
            if (Context is not IAppSession { SessionID: { } sessionId } typedCtx || reader.Remaining == 0)
            {
                return null;
            }

            if (!_sessionRefHolder.TryGetValue(sessionId, out var mapper))
            {
                mapper = new RegionTypeMapping(0, NosCore.Shared.Enumerations.RegionType.EN);
                _sessionRefHolder[sessionId] = mapper;

                // A session is marked closed before its mapping is removed, so this check comes after the add.
                if (typedCtx.SessionID == null || typedCtx.State == SessionState.Closed)
                {
                    _sessionRefHolder.TryRemove(sessionId, out _);
                    return null;
                }
            }
            byte[] frameData;

            if (_useDelimiter)
            {
                var delimiter = FrameDelimiter.GetDelimiter(mapper.SessionId, mapper.SessionId == 0);

                if (!reader.TryReadTo(out ReadOnlySequence<byte> frame, delimiter, advancePastDelimiter: true))
                {
                    return null;
                }

                frameData = frame.ToArray();
            }
            else
            {
                frameData = reader.UnreadSequence.ToArray();
                reader.Advance(reader.Remaining);
            }

            var filteredData = ApplyFilters(frameData);
            if (filteredData == null)
            {
                return null;
            }

            var packets = _decoder.Decode(sessionId, filteredData.AsSpan());

            return new NosPackageInfo { Packets = packets };
        }

#pragma warning restore CS8603

        private byte[]? ApplyFilters(byte[] data)
        {
            byte[]? currentData = data;
            var typedCtx = Context as IAppSession;
            foreach (var filter in _requestFilters)
            {
                if (currentData == null || typedCtx?.RemoteEndPoint == null)
                {
                    return null;
                }
                currentData = filter.Filter(typedCtx.RemoteEndPoint, currentData.AsSpan());
            }
            return currentData;
        }

        public void Reset()
        {
            NextFilter = null;
        }
    }
}
