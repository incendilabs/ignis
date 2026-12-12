/*
 * Copyright (c) 2026, Incendi <info@incendi.no>
 *
 * SPDX-License-Identifier: BSD-3-Clause
 */

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { completeLogin, readSession, startLogin } from "./auth-adapter.server";

beforeEach(() => {
  vi.stubEnv("IGNIS_AUTH_ISSUER", "https://issuer.example");
  vi.stubEnv("IGNIS_WEB_APP_URL", "https://app.example");
  vi.stubEnv("IGNIS_WEB_CLIENT_ID", "ignis-web");
  vi.stubEnv("IGNIS_WEB_CLIENT_SECRET", "secret");
  vi.stubEnv("IGNIS_WEB_SESSION_SECRET", "0".repeat(64));
});

afterEach(() => {
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
});

describe("startLogin", () => {
  it("throws when the authorization server can't be reached, so the error page shows", async () => {
    vi.stubGlobal("fetch", vi.fn().mockRejectedValue(new Error("ECONNREFUSED")));

    await expect(startLogin(new Request("https://app.example/auth/login"))).rejects.toThrow(
      "Authorization server unavailable",
    );
  });
});

describe("completeLogin", () => {
  it("returns home when there is no login under way", async () => {
    const response = await completeLogin(
      new Request("https://app.example/auth/callback?code=abc&state=xyz"),
    );

    const location = new URL(response.headers.get("Location") ?? "", "https://app.example");
    expect(location.origin + location.pathname).toBe("https://app.example/");
  });
});

describe("readSession", () => {
  it.each([
    ["no cookie", undefined],
    ["a session from fides-auth 0.x", "session=old; session_at=old"],
    ["an unreadable session", "__Host-session=tampered"],
  ])("returns null for %s", async (_, cookie) => {
    const headers = cookie === undefined ? undefined : { Cookie: cookie };

    expect(await readSession(new Request("https://app.example/", { headers }))).toBeNull();
  });
});
