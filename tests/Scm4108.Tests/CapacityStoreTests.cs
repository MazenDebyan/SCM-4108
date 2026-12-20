extern alias CapacitySvc;

using CapacitySvc::Scm4108.CapacityService.Configuration;
using CapacitySvc::Scm4108.CapacityService.Models;
using CapacitySvc::Scm4108.CapacityService.Services;
using Xunit;

namespace Scm4108.Tests;

public sealed class CapacityStoreTests
{
    private static AssignmentConfig LoadDefaultConfig() => AssignmentConfig.Load();

    private static AssignmentConfig CreateSmallConfig(int r1Capacity = 4, int r2Capacity = 2, int maxSeats = 3) =>
        new()
        {
            StudentIdLastFour = "4107",
            AssignmentNumber = 4108,
            Project = "Events",
            ServiceA = "Booking Management",
            ServiceB = "Ticket Capacity",
            Namespace = "scm-4108",
            BusinessRule = new BusinessRuleConfig
            {
                Description = "Reserve no more than 3 seats per booking.",
                MaxSeatsPerBooking = maxSeats
            },
            Resources =
            [
                new ResourceConfig { ResourceId = "4108-R1", Name = "Event Hall A", InitialCapacity = r1Capacity },
                new ResourceConfig { ResourceId = "4108-R2", Name = "Event Hall B", InitialCapacity = r2Capacity }
            ]
        };

    [Fact]
    public void LoadsSharedAssignmentConfig_WithVerifiedValues()
    {
        var config = LoadDefaultConfig();

        Assert.Equal("4107", config.StudentIdLastFour);
        Assert.Equal(4108, config.AssignmentNumber);
        Assert.Equal("Events", config.Project);
        Assert.Equal("scm-4108", config.Namespace);
        Assert.Equal(3, config.BusinessRule.MaxSeatsPerBooking);
        Assert.Equal(3, config.Resources.Count);

        var store = new CapacityStore(config);
        Assert.Equal(4128, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);
        Assert.Equal(4133, store.GetAvailability("4108-R2").Snapshot!.RemainingCapacity);
        Assert.Equal(4138, store.GetAvailability("4108-R3").Snapshot!.RemainingCapacity);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(10)]
    public void Reserve_RejectsInvalidSeatCount_LeavesStateUnchanged(int invalidSeats)
    {
        var store = new CapacityStore(LoadDefaultConfig());

        var result = store.Reserve("B-1", "4108-R1", invalidSeats);

        Assert.False(result.Success);
        Assert.Equal(CapacityErrorKind.InvalidArgument, result.ErrorKind);
        Assert.Equal(4128, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);
        Assert.Equal(0, store.GetAvailability("4108-R1").Snapshot!.ReservedSeats);
    }

    [Fact]
    public void Reserve_ValidBoundaries_OneAndThreeSeats_Succeeds()
    {
        var store = new CapacityStore(LoadDefaultConfig());

        var r1 = store.Reserve("B-1", "4108-R1", 1);
        var r2 = store.Reserve("B-2", "4108-R1", 3);

        Assert.True(r1.Success);
        Assert.Equal(4127, r1.RemainingCapacity);
        Assert.True(r2.Success);
        Assert.Equal(4124, r2.RemainingCapacity);
        Assert.Equal(4, store.GetAvailability("4108-R1").Snapshot!.ReservedSeats);
    }

    [Fact]
    public void Reserve_UnknownResource_ReturnsNotFound_LeavesStateUnchanged()
    {
        var store = new CapacityStore(LoadDefaultConfig());

        var result = store.Reserve("B-1", "9999-UNKNOWN", 2);

        Assert.False(result.Success);
        Assert.Equal(CapacityErrorKind.NotFound, result.ErrorKind);
        Assert.Equal(4128, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);
    }

    [Fact]
    public void Reserve_DuplicateBookingId_ReturnsAlreadyExists_LeavesStateUnchanged()
    {
        var store = new CapacityStore(LoadDefaultConfig());
        Assert.True(store.Reserve("B-1", "4108-R1", 2).Success);

        var dup = store.Reserve("B-1", "4108-R1", 1);

        Assert.False(dup.Success);
        Assert.Equal(CapacityErrorKind.AlreadyExists, dup.ErrorKind);
        Assert.Equal(4126, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);
    }

    [Fact]
    public void Reserve_InsufficientCapacity_RejectsAndLeavesStateUnchanged()
    {
        var store = new CapacityStore(CreateSmallConfig(r1Capacity: 4));
        Assert.True(store.Reserve("B-1", "4108-R1", 3).Success);

        var failed = store.Reserve("B-2", "4108-R1", 2);

        Assert.False(failed.Success);
        Assert.Equal(CapacityErrorKind.InsufficientCapacity, failed.ErrorKind);
        Assert.Equal(1, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);
        Assert.Equal(3, store.GetAvailability("4108-R1").Snapshot!.ReservedSeats);
    }

    [Fact]
    public void Adjust_SameResource_UpdatesDeltaAndRejectsOverCapacity()
    {
        var store = new CapacityStore(CreateSmallConfig(r1Capacity: 4));
        Assert.True(store.Reserve("B-1", "4108-R1", 2).Success);
        Assert.True(store.Reserve("B-2", "4108-R1", 1).Success); // remaining = 1

        // Grow B-1 from 2 -> 3 (delta +1, succeeds, remaining = 0)
        var growOk = store.Adjust("B-1", "4108-R1", 3);
        Assert.True(growOk.Success);
        Assert.Equal(0, growOk.RemainingCapacity);

        // Try to grow B-2 from 1 -> 2 (delta +1, fails, state unchanged)
        var growFail = store.Adjust("B-2", "4108-R1", 2);
        Assert.False(growFail.Success);
        Assert.Equal(CapacityErrorKind.InsufficientCapacity, growFail.ErrorKind);
        Assert.Equal(0, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);

        // Shrink B-1 from 3 -> 1 (delta -2, succeeds, remaining = 2)
        var shrink = store.Adjust("B-1", "4108-R1", 1);
        Assert.True(shrink.Success);
        Assert.Equal(2, shrink.RemainingCapacity);
    }

    [Fact]
    public void Adjust_CrossResource_AtomicMoveOrUnchangedOnFailure()
    {
        var store = new CapacityStore(CreateSmallConfig(r1Capacity: 4, r2Capacity: 2));
        Assert.True(store.Reserve("B-1", "4108-R1", 3).Success); // R1 remaining=1, R2 remaining=2

        // Move 3 seats to R2 (capacity 2) -> must fail, leaving BOTH unchanged
        var moveFail = store.Adjust("B-1", "4108-R2", 3);
        Assert.False(moveFail.Success);
        Assert.Equal(CapacityErrorKind.InsufficientCapacity, moveFail.ErrorKind);
        Assert.Equal(1, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);
        Assert.Equal(2, store.GetAvailability("4108-R2").Snapshot!.RemainingCapacity);

        // Move 2 seats to R2 -> succeeds atomically
        var moveOk = store.Adjust("B-1", "4108-R2", 2);
        Assert.True(moveOk.Success);
        Assert.Equal(4, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);
        Assert.Equal(0, store.GetAvailability("4108-R2").Snapshot!.RemainingCapacity);
    }

    [Fact]
    public void Release_PreventsDuplicateRelease_AndRejectsSubsequentAdjust()
    {
        var store = new CapacityStore(LoadDefaultConfig());
        Assert.True(store.Reserve("B-1", "4108-R1", 2).Success);
        Assert.Equal(4126, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);

        var firstRelease = store.Release("B-1");
        Assert.True(firstRelease.Success);
        Assert.Equal(4128, firstRelease.RemainingCapacity);

        var duplicateRelease = store.Release("B-1");
        Assert.False(duplicateRelease.Success);
        Assert.Equal(CapacityErrorKind.DuplicateRelease, duplicateRelease.ErrorKind);
        Assert.Equal(4128, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);

        var adjustAfterRelease = store.Adjust("B-1", "4108-R1", 1);
        Assert.False(adjustAfterRelease.Success);
        Assert.Equal(CapacityErrorKind.BookingReleased, adjustAfterRelease.ErrorKind);
    }

    [Fact]
    public void Reset_RestoresInitialCapacitiesAndClearsReservations()
    {
        var store = new CapacityStore(LoadDefaultConfig());
        Assert.True(store.Reserve("B-1", "4108-R1", 3).Success);
        Assert.True(store.Reserve("B-2", "4108-R2", 2).Success);
        Assert.True(store.Reserve("B-3", "4108-R3", 1).Success);

        var reset = store.Reset();

        Assert.Equal(3, reset.Count);
        Assert.Equal(4128, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);
        Assert.Equal(4133, store.GetAvailability("4108-R2").Snapshot!.RemainingCapacity);
        Assert.Equal(4138, store.GetAvailability("4108-R3").Snapshot!.RemainingCapacity);

        // Previous booking ID can be reserved again after full reset
        Assert.True(store.Reserve("B-1", "4108-R1", 1).Success);
    }

    [Fact]
    public void Reserve_ConcurrentRequests_NeverOversells()
    {
        var store = new CapacityStore(CreateSmallConfig(r1Capacity: 6, maxSeats: 3));
        var results = Enumerable.Range(1, 20)
            .AsParallel()
            .Select(i => store.Reserve($"B-{i}", "4108-R1", 3))
            .ToList();

        Assert.Equal(2, results.Count(r => r.Success));
        Assert.Equal(18, results.Count(r => !r.Success && r.ErrorKind == CapacityErrorKind.InsufficientCapacity));
        Assert.Equal(0, store.GetAvailability("4108-R1").Snapshot!.RemainingCapacity);
        Assert.Equal(6, store.GetAvailability("4108-R1").Snapshot!.ReservedSeats);
    }
}
