# Fixed-quota region route planning

## Request and owner lifetime

A follower can keep one region request across ticks. The request freezes the start feet, goal region,
agent radius, query budget and the straightener's one-shot fallback. The request uses the same edge
order, costs, progress scoring and waypoint rules as synchronous planning. For those inputs it returns
the same status, waypoint count, kinds, layers and position bits under every quota schedule. A quota
cut never publishes a provisional route. Complete, Partial and Unreachable are all finished results.

A request takes one prewarmed workspace from its profile's pool. The lease covers start admission,
region membership, search, reconstruction and optional route straightening. The same pool serves the
profile and any of its bound straighteners. If a lease is busy, requests queue in arrival order and
spend nothing until granted one. Completion, cancellation and Reset release the lease. The oldest
waiter gets it immediately and starts work on its own next tick. Disposing the pool cancels all leased
and queued requests. A finished route already released its lease and can still be adopted.

The pool validates profile identity and query limits before acquiring a lease or consuming the
straightener's fallback. Start admission and each shortcut guard use the same capture, height and
crossing rules as synchronous admission. Each guard resolves both endpoints and their layers, scans
footprint rows and columns, then checks directed crossings. Straightening retains required anchors and
checks the centre, positive and negative side lines in order. The cursors retain scan state between
calls without allocating a scan buffer. Beginning a request allocates its handle.
A workspace is a native search that keeps its memory between requests, and a nonempty published route allocates its result.

While the route is pending, the follower drops the previous path and holds at zero motion.
`MoveToRange` preserves its stall window during this wait. An exhausted Partial route's cooldown
wait still counts toward stall. A begin that finishes immediately can steer on that call. If a later
slice finishes, it still holds on that call and the owner considers adoption on the next tick that
processes it. A suspended mover leaves the request in place. This keeps a final slice and an
expensive steering or arrival step on separate calls.

Adoption checks current membership first. It accepts the result if the actual feet equal the frozen
start or resolve to the same admitted start node. Otherwise the follower starts from the current feet.
Goal drift alone lets the request finish, so a moving target cannot starve a request by repeatedly
restarting it. After adoption the usual goal drift, corridor and terminal checks can refresh the route.
Target identity, teleport and manual cancellation require Reset. Changing the mover's target shape,
range or capsule clears pending work through its shape reset.

Consumers opt in through a follower or a mover. Direct request handles and straightener-specific
pools stay engine-owned so the public route goes through the owner and its space, lease, budget and
adoption checks. Point queries and custom planners plan synchronously. A view with excluded areas plans in slices too,
because its native view holds the refused cells, steps and links before the first question.

## Work contract

Every indivisible operation spends a fixed positive integer weight. A call runs the first operation
and then stops before any next operation that would exceed the quota. It spends at most the larger of
its quota and the largest weight. `PathPlanningConfig.MinimumQuotaUnits` covers the largest weight.
A held request with total work W greater than zero finishes within W calls with a workspace. For a
fixed quota q at least the largest weight L, a nonfinal call spends at least q - L + 1, so the request
finishes within `ceil(W / (q - L + 1))` calls. A zero-work request finishes on the first call with a
workspace. A mover that is suspended or waiting for a lease makes no advances on those ticks.

Equal frozen inputs spend equal units. Publication additionally
depends on the owner's calls and quotas, exact workspace grant order and adoption. To replay it,
hold simulation inputs, engine version, quotas, pool sizes and memberships, per-tick call order and
Reset or cancellation events fixed. The numeric kernel also determines cross-platform bit equality.

A weight counts work, so data can change its elapsed cost. An edge may push to a heap, a captured column
may hold many surfaces and publication may allocate storage for a large route. A goal that is a function of the caller
is asked for all its cells on the first advance. The quota leaves those times and first-use costs unbounded. Synchronous
queries run the same native search to its end without leasing a workspace.

## Weight table

| Work kind | Units | One operation |
| --- | ---: | --- |
| Layer | 2 | Probe one layer while resolving the starting feet. |
| Snap | 2 | Test one candidate cell for a snapped start. |
| MemberBox | 2 | Prepare the candidate region bounds for one layer. |
| Member | 4 | Test one candidate cell and record its membership. |
| CertificateLabel | 1 | Check one region member's connectivity label. |
| CertificateProgress | 1 | Compare one node in the certified component against one member. |
| Seed | 4 | Seed the open set with the start node. |
| Pop | 4 | Take one open-set entry and check its search state. |
| SearchProgress | 1 | Compare the current search node against one region member. |
| Neighbor | 6 | Test one ordinary neighbour, including a possible heap push. |
| Link | 3 | Test one stored directed link, including a possible heap push. |
| Parent | 1 | Follow one parent during reconstruction. |
| Reverse | 1 | Swap one pair while reversing the reconstructed chain. |
| Decode | 2 | Decode one node as a waypoint. |
| Allocate | 2 | Allocate the finished search route's waypoint array. |
| Copy | 1 | Copy one decoded waypoint into that array. |
| EndpointStart | 3 | Validate an endpoint and set up its footprint bounds. |
| SegmentStart | 3 | Validate and set up one swept segment footprint. |
| FootprintRow | 3 | Project the conservative candidate bounds of one footprint row. |
| FootprintColumn | 7 | Test exact geometry and the surfaces in one captured column. |
| EndpointLayer | 5 | Test one endpoint layer's surface against the current nearest candidate. |
| CellCrossing | 6 | Check one directed graph crossing, including a cross-layer Stair. |
| ValidateFeet | 5 | Check one raw waypoint's resting feet. |
| Candidate | 7 | Test one shortcut candidate's predecessor, kind, layer and resting feet. |
| SideOffsets | 5 | Compute one pair of side offsets after the centre guard passes. |
| KeepAnchor | 5 | Check and record one retained waypoint in prewarmed storage. |
| StraighteningAllocate | 2 | Allocate the final straightened waypoint array. |
| StraighteningCopy | 1 | Copy one retained waypoint into that array. |

## Calibration

The weights were calibrated on 2026-11-22 on the managed search that came before the native one, with fixed fixtures and
windows of one work kind (Apple M2 Max, tiered compilation off). They priced a unit at about 6 ns there, and 2.7 ns in a
search without a way out. The native search keeps the table and not the prices: a weight decides on which tick a route is
ready, so a new table would move replays. The publication digests in the tests pin those ticks.

The table is not the one that spread the price of a unit least. That one had an operation of 12 units, and this one has none
above 7. The largest operation is the quota floor of `PathPlanningConfig.MinimumQuotaUnits`, and a call leaves at most 6 units
unused when its next operation does not fit. See the [consumer guide](../USING-KHAOZENGINE.md#planning-routes-across-calls) for choosing a quota on your own hardware.
