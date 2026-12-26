namespace ForgePath;

public enum VendorTravelAction { Wait, Mount, Walk, Ride, Fly, Dismount, Interact, TimedOut }

/// <summary>Bounded, non-spamming mount transitions for one vendor leg.
/// Game conditions, not a submitted action, confirm mount/dismount completion.</summary>
public sealed class VendorTravel
{
    private DateTime? mountDeadline, arrivalDeadline, unmountedSince;
    private DateTime nextDismount;

    public void Reset()
    {
        mountDeadline = arrivalDeadline = unmountedSince = null;
        nextDismount = DateTime.MinValue;
    }

    public VendorTravelAction Depart(DateTime now, bool autoMount, bool autoFly, float distance,
        int mountDistance, bool mounted, bool airborne, bool busy, bool canMount, bool canFly)
    {
        if (busy) return VendorTravelAction.Wait;
        if (mounted)
            return autoFly && canFly
                ? VendorTravelAction.Fly : VendorTravelAction.Ride;
        if (!autoMount || distance < Math.Clamp(mountDistance, 5, 200))
            return VendorTravelAction.Walk;
        if (mountDeadline is { } end)
            return now < end ? VendorTravelAction.Wait : VendorTravelAction.Walk;
        if (!canMount) return VendorTravelAction.Walk;
        mountDeadline = now.AddSeconds(7);
        return VendorTravelAction.Mount;
    }

    public void MountRejected(DateTime now) => mountDeadline = now;

    public void BeginArrival(DateTime now)
    {
        arrivalDeadline = now.AddSeconds(25);
        unmountedSince = null;
        nextDismount = now;
    }

    public VendorTravelAction Arrive(DateTime now, bool mounted, bool airborne, bool busy)
    {
        if (arrivalDeadline is not { } end || now >= end) return VendorTravelAction.TimedOut;
        if (busy || mounted || airborne)
        {
            unmountedSince = null;
            if (busy || now < nextDismount) return VendorTravelAction.Wait;
            nextDismount = now.AddMilliseconds(1500);
            return VendorTravelAction.Dismount;
        }
        unmountedSince ??= now;
        return now - unmountedSince.Value >= TimeSpan.FromMilliseconds(650)
            ? VendorTravelAction.Interact : VendorTravelAction.Wait;
    }
}
