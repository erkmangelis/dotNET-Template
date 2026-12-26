using Microsoft.Extensions.Time.Testing;

namespace MyProject.Server.UnitTests;

public sealed class TokenBucketTests
{
    [Fact]
    public void A_burst_passes_then_the_steady_rate_is_enforced()
    {
        var time = new FakeTimeProvider();
        var bucket = new TokenBucket(perSecond: 10, burst: 5, time);

        Assert.Equal(5, Enumerable.Range(0, 20).Count(_ => bucket.TryTake()));

        time.Advance(TimeSpan.FromMilliseconds(300));
        Assert.Equal(3, Enumerable.Range(0, 20).Count(_ => bucket.TryTake()));
    }

    [Fact]
    public void A_long_rest_refills_to_the_burst_and_no_more()
    {
        var time = new FakeTimeProvider();
        var bucket = new TokenBucket(perSecond: 10, burst: 5, time);
        while (bucket.TryTake())
        {
        }

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(5, Enumerable.Range(0, 20).Count(_ => bucket.TryTake()));
    }
}
