/*
 * Copyright (c) 2026, Incendi <info@incendi.no>
 *
 * SPDX-License-Identifier: BSD-3-Clause
 */

import { beforeEach, describe, expect, it, vi } from "vitest";

import { readSession } from "./auth-adapter.server";
import type { Session } from "./session";
import { getSessionFromRequest, getSessionStateFromRequest, requireSession } from "./session.server";
import { SessionStatus } from "./session-status";

vi.mock("./auth-adapter.server", () => ({ readSession: vi.fn() }));

const request = new Request("https://app.example/resources?page=2");

function sessionExpiringIn(seconds: number): Session {
  return {
    accessToken: "token",
    accessTokenExpiresAt: new Date(Date.now() + seconds * 1000).toISOString(),
    scopes: ["openid"],
    user: { name: "Leo Losen", email: "leo@example.com" },
  };
}

beforeEach(() => {
  vi.mocked(readSession).mockReset();
});

describe("getSessionStateFromRequest", () => {
  it("reports ANONYMOUS without a session", async () => {
    vi.mocked(readSession).mockResolvedValue(null);

    expect(await getSessionStateFromRequest(request)).toEqual({
      status: SessionStatus.Anonymous,
      session: null,
    });
  });

  it("reports VALID while the access token is live", async () => {
    const session = sessionExpiringIn(3600);
    vi.mocked(readSession).mockResolvedValue(session);

    expect(await getSessionStateFromRequest(request)).toEqual({ status: SessionStatus.Valid, session });
  });

  it("reports VALID when the expiry is unknown", async () => {
    vi.mocked(readSession).mockResolvedValue({
      ...sessionExpiringIn(0),
      accessTokenExpiresAt: null,
    });

    expect((await getSessionStateFromRequest(request)).status).toBe(SessionStatus.Valid);
  });

  it("reports EXPIRED but keeps the session once the access token has lapsed", async () => {
    const session = sessionExpiringIn(-10);
    vi.mocked(readSession).mockResolvedValue(session);

    expect(await getSessionStateFromRequest(request)).toEqual({ status: SessionStatus.Expired, session });
  });
});

describe("getSessionFromRequest", () => {
  it("returns the session only while the access token is valid", async () => {
    const session = sessionExpiringIn(3600);
    vi.mocked(readSession).mockResolvedValue(session);

    expect(await getSessionFromRequest(request)).toEqual(session);
  });

  it("returns null once the access token has expired, gating privileged calls", async () => {
    vi.mocked(readSession).mockResolvedValue(sessionExpiringIn(-10));

    expect(await getSessionFromRequest(request)).toBeNull();
  });
});

describe("requireSession", () => {
  it("throws a redirect to login that returns to the requested page", async () => {
    vi.mocked(readSession).mockResolvedValue(null);

    const thrown: unknown = await requireSession(request).catch((error: unknown) => error);

    expect(thrown).toBeInstanceOf(Response);
    expect((thrown as Response).headers.get("Location")).toBe(
      "/auth/login?returnTo=%2Fresources%3Fpage%3D2",
    );
  });
});
