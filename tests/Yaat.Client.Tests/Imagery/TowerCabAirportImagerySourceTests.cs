using System.Net;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Tests.Authoring;

namespace Yaat.Client.Tests.Imagery;

/// <summary>
/// The Airport Editor's tower-cab image source over its fetch seam and the real image service: the two most recently used
/// airports keep their decoded image, so reopening one decodes nothing and a third airport evicts the least recently used;
/// a request whose last caller leaves before the decode skips it and keeps the downloaded file, and a decode that finished
/// after every caller left disposes its image because no snapshot ever drew it.
/// </summary>
public sealed class TowerCabAirportImagerySourceTests
{
    private const string BaseUrl = "https://example.invalid/towercab";

    [Fact]
    public async Task ReopenOfTheSameAirport_DecodesOnce()
    {
        int decodes = 0;
        TowerCabImage decoded = NewImage();
        var source = new TowerCabAirportImagerySource(
            () => BaseUrl,
            (_, _, _, _) =>
            {
                Interlocked.Increment(ref decodes);
                return Task.FromResult<TowerCabImage?>(decoded);
            }
        );
        CancellationToken ct = TestContext.Current.CancellationToken;

        TowerCabImage? first = await source.GetAsync("ZOA", "OAK", null, ct);
        TowerCabImage? second = await source.GetAsync("ZOA", "OAK", null, ct);

        Assert.Same(decoded, first);
        Assert.Same(decoded, second);
        Assert.Equal(1, Volatile.Read(ref decodes));
    }

    [Fact]
    public async Task ThirdAirport_EvictsTheLeastRecentlyUsed()
    {
        int decodes = 0;
        TowerCabImage oak = NewImage();
        TowerCabImage sfo = NewImage();
        TowerCabImage sjc = NewImage();
        var source = new TowerCabAirportImagerySource(
            () => BaseUrl,
            (_, _, airport, _) =>
            {
                Interlocked.Increment(ref decodes);
                return Task.FromResult<TowerCabImage?>(
                    airport switch
                    {
                        "OAK" => oak,
                        "SFO" => sfo,
                        _ => sjc,
                    }
                );
            }
        );
        CancellationToken ct = TestContext.Current.CancellationToken;

        Assert.Same(oak, await source.GetAsync("ZOA", "OAK", null, ct));
        Assert.Same(sfo, await source.GetAsync("ZOA", "SFO", null, ct));
        Assert.Same(oak, await source.GetAsync("ZOA", "OAK", null, ct));
        Assert.Same(sjc, await source.GetAsync("ZOA", "SJC", null, ct));
        Assert.Equal(3, Volatile.Read(ref decodes));

        // OAK was used again after SFO, so SJC's arrival evicted SFO; OAK is still the cached image, and the evicted image
        // is left to its finalizer rather than disposed, because a queued snapshot may still draw it.
        Assert.Same(oak, await source.GetAsync("ZOA", "OAK", null, ct));
        Assert.Equal(3, Volatile.Read(ref decodes));
        Assert.NotEqual(IntPtr.Zero, sfo.Image.Handle);

        Assert.Same(sfo, await source.GetAsync("ZOA", "SFO", null, ct));
        Assert.Equal(4, Volatile.Read(ref decodes));
    }

    [Fact]
    public async Task LastWaiterCancelsBeforeTheDecode_SkipsTheDecode()
    {
        string cacheDir = TempCacheDir();
        var time = new FakeTimeProvider();
        var body = new GatedBody([1, 2, 3, 4, 5, 6, 7, 8]);
        var handler = new StubMapHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));
        int decodes = 0;
        using var service = new TowerCabImageService(
            handler,
            time,
            cacheDir,
            (_, _) =>
            {
                Interlocked.Increment(ref decodes);
                return NewImage();
            }
        );
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new TowerCabAirportImagerySource(
            () => BaseUrl,
            async (baseUrl, artcc, airport, progress) =>
            {
                try
                {
                    return await service.GetImageAsync(baseUrl, artcc, airport, highRes: true, progress);
                }
                finally
                {
                    finished.TrySetResult();
                }
            }
        );
        CancellationToken ct = TestContext.Current.CancellationToken;
        try
        {
            using var cancel = new CancellationTokenSource();
            Task<TowerCabImage?> load = source.GetAsync("ZOA", "OAK", null, cancel.Token);
            await body.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);

            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);

            body.Release.TrySetResult();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);

            Assert.Equal(0, Volatile.Read(ref decodes));
            Assert.True(File.Exists(Path.Combine(cacheDir, "ZOA", "OAK-HighRes.jpg")));
        }
        finally
        {
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task OneOfTwoWaitersCancels_TheOtherStillGetsTheImage()
    {
        int decodes = 0;
        var fetched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<TowerCabImage?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new TowerCabAirportImagerySource(
            () => BaseUrl,
            (_, _, _, _) =>
            {
                Interlocked.Increment(ref decodes);
                fetched.TrySetResult();
                return answer.Task;
            }
        );
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var cancelFirst = new CancellationTokenSource();

        Task<TowerCabImage?> first = source.GetAsync("ZOA", "OAK", null, cancelFirst.Token);
        Task<TowerCabImage?> second = source.GetAsync("ZOA", "OAK", null, ct);
        await fetched.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);

        await cancelFirst.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        TowerCabImage image = NewImage();
        answer.SetResult(image);
        Assert.Same(image, await second);
        Assert.Equal(1, Volatile.Read(ref decodes));
    }

    [Fact]
    public async Task DecodeFinishesAfterEveryWaiterLeft_DisposesTheImage()
    {
        var fetched = new TaskCompletionSource<IProgress<TowerCabDownloadProgress>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<TowerCabImage?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new TowerCabAirportImagerySource(
            () => BaseUrl,
            (_, _, _, progress) =>
            {
                fetched.TrySetResult(progress);
                return answer.Task;
            }
        );
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var cancel = new CancellationTokenSource();

        Task<TowerCabImage?> load = source.GetAsync("ZOA", "OAK", null, cancel.Token);
        IProgress<TowerCabDownloadProgress> request = await fetched.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);

        TowerCabImage image = NewImage();
        Assert.NotEqual(IntPtr.Zero, image.Image.Handle);
        answer.SetResult(image);

        TowerCabImage? result = await ((ITowerCabRequest)request).Completion.WaitAsync(TimeSpan.FromSeconds(30), ct);

        Assert.Null(result);
        Assert.Equal(IntPtr.Zero, image.Image.Handle);
    }

    [Fact]
    public async Task AJoinAfterTheSkipDecision_StartsAFreshRequestAndGetsTheImage()
    {
        TowerCabImage decoded = NewImage();
        int runs = 0;
        var beforeDecision = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var afterDecision = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decided = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new TowerCabAirportImagerySource(
            () => BaseUrl,
            async (_, _, _, progress) =>
            {
                if (Interlocked.Increment(ref runs) > 1)
                {
                    return decoded;
                }

                await beforeDecision.Task;
                bool skipped = ((ITowerCabRequest)progress).TrySkipDecode();
                decided.TrySetResult(skipped);
                if (skipped)
                {
                    return null;
                }

                await afterDecision.Task;
                return decoded;
            }
        );
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var cancel = new CancellationTokenSource();

        Task<TowerCabImage?> first = source.GetAsync("ZOA", "OAK", null, cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        beforeDecision.SetResult();
        Assert.True(await decided.Task.WaitAsync(TimeSpan.FromSeconds(30), ct));

        Task<TowerCabImage?> second = source.GetAsync("ZOA", "OAK", null, ct);
        afterDecision.SetResult();

        Assert.Same(decoded, await second.WaitAsync(TimeSpan.FromSeconds(30), ct));
        Assert.Equal(2, Volatile.Read(ref runs));
    }

    [Fact]
    public async Task AFreshWaiterBeforeTheSkipCheck_GetsTheImage()
    {
        TowerCabImage decoded = NewImage();
        int runs = 0;
        var beforeDecision = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var afterDecision = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decided = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new TowerCabAirportImagerySource(
            () => BaseUrl,
            async (_, _, _, progress) =>
            {
                Interlocked.Increment(ref runs);
                await beforeDecision.Task;
                bool skipped = ((ITowerCabRequest)progress).TrySkipDecode();
                decided.TrySetResult(skipped);
                if (skipped)
                {
                    return null;
                }

                await afterDecision.Task;
                return decoded;
            }
        );
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var cancel = new CancellationTokenSource();

        Task<TowerCabImage?> first = source.GetAsync("ZOA", "OAK", null, cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        // The first caller has left, but this one joins the same request before its decode is skipped.
        Task<TowerCabImage?> second = source.GetAsync("ZOA", "OAK", null, ct);
        beforeDecision.SetResult();
        Assert.False(await decided.Task.WaitAsync(TimeSpan.FromSeconds(30), ct));
        afterDecision.SetResult();

        Assert.Same(decoded, await second.WaitAsync(TimeSpan.FromSeconds(30), ct));
        Assert.Equal(1, Volatile.Read(ref runs));
    }

    private static TowerCabImage NewImage()
    {
        using var bitmap = new SKBitmap(4, 4);
        return new TowerCabImage(SKImage.FromBitmap(bitmap), 37.70, -122.25, 37.74, -122.19);
    }

    private static string TempCacheDir() => Path.Combine(Path.GetTempPath(), "yaat-towercab-" + Guid.NewGuid().ToString("N"));

    // A response body that waits for the test's release before yielding its bytes once, then ends.
    private sealed class GatedBody(byte[] bytes) : Stream
    {
        private int _offset;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            int count = Math.Min(buffer.Length, bytes.Length - _offset);
            bytes.AsSpan(_offset, count).CopyTo(buffer.Span);
            _offset += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
