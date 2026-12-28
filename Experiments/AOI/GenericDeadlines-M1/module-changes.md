M1a: introduced vendor-neutral public interface, owner, receipt, delivery and issuance helpers for external providers.
M1b: new isolated reference implementation with fixed capacity and eager cancellation, stable absolute-deadline ordering and fail-closed version exhaustion. No AOI candidate/default/scene changes. No wheel, scheduler registry, wall-clock worker or third-party source in M1.
M1c: isolated externally compiled caller fixtures and one-slot fake exercise interchangeability; tests were not copied from any vendor.
