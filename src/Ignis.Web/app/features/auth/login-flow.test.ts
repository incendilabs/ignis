/*
 * Copyright (c) 2026, Incendi <info@incendi.no>
 *
 * SPDX-License-Identifier: BSD-3-Clause
 */

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { completeLogin, logout, readSession, startLogin } from "./auth-adapter.server";

// Uses only the adapter's own functions, so it holds whichever auth library is behind them.

const ISSUER = "https://issuer.example";
const APP = "https://app.example";

let state = "";
let nonce: string | null = null;

beforeEach(() => {
  state = "";
  nonce = null;
  vi.stubEnv("IGNIS_AUTH_ISSUER", ISSUER);
  vi.stubEnv("IGNIS_WEB_APP_URL", APP);
  vi.stubEnv("IGNIS_WEB_CLIENT_ID", "ignis-web");
  vi.stubEnv("IGNIS_WEB_CLIENT_SECRET", "secret");
  vi.stubEnv("IGNIS_WEB_SESSION_SECRET", "0".repeat(64));
  vi.stubGlobal("fetch", vi.fn(fakeProvider));
});

afterEach(() => {
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
});

describe("login flow", () => {
  it("logs in, returns to the requested page, and logs out", async () => {
    const browser = new Browser();

    const login = await browser.send(startLogin, "/auth/login?returnTo=%2Fresources%3Fpage%3D2");
    const authorizeUrl = new URL(login.headers.get("Location") ?? "");
    expect(authorizeUrl.origin).toBe(ISSUER);
    expect(authorizeUrl.searchParams.get("request_uri")).toBe("urn:example:par");

    const callback = await browser.send(completeLogin, `/auth/callback?code=abc&state=${state}&iss=${ISSUER}`);
    expect(new URL(callback.headers.get("Location") ?? "", APP).href).toBe(`${APP}/resources?page=2`);

    const session = await readSession(browser.request("/"));
    expect(session).toMatchObject({
      accessToken: "opaque-access-token",
      scopes: ["openid", "operations.read"],
      user: { name: "Leo Losen", email: "leo@example.com" },
    });
    expect(Date.parse(session?.accessTokenExpiresAt ?? "")).toBeGreaterThan(Date.now());

    const signOut = await browser.send(logout, "/auth/logout", "POST");
    const endSessionUrl = new URL(signOut.headers.get("Location") ?? "");
    expect(endSessionUrl.origin + endSessionUrl.pathname).toBe(`${ISSUER}/endsession`);
    // Compared character by character with the client's PostLogoutRedirectUris: no trailing slash.
    expect(endSessionUrl.searchParams.get("post_logout_redirect_uri")).toBe(APP);
    expect(await readSession(browser.request("/"))).toBeNull();
  });

  it.each(["https://evil.example/", "//evil.example", "/\\evil.example", `${APP}//evil.example`])(
    "doesn't leave the app for returnTo=%s",
    async (returnTo) => {
      const browser = new Browser();
      await browser.send(startLogin, `/auth/login?returnTo=${encodeURIComponent(returnTo)}`);

      const callback = await browser.send(completeLogin, `/auth/callback?code=abc&state=${state}&iss=${ISSUER}`);

      expect(new URL(callback.headers.get("Location") ?? "", APP).origin).toBe(APP);
    },
  );

  it("starts no session when the callback's state doesn't match", async () => {
    const browser = new Browser();
    await browser.send(startLogin, "/auth/login");

    await browser.send(completeLogin, `/auth/callback?code=abc&state=forged&iss=${ISSUER}`);

    expect(await readSession(browser.request("/"))).toBeNull();
  });
});

async function fakeProvider(input: string | URL | Request, init?: RequestInit): Promise<Response> {
  const request = new Request(input, init);
  switch (new URL(request.url).pathname) {
    case "/.well-known/openid-configuration":
      return Response.json({
        issuer: ISSUER,
        authorization_endpoint: `${ISSUER}/authorize`,
        token_endpoint: `${ISSUER}/token`,
        pushed_authorization_request_endpoint: `${ISSUER}/par`,
        end_session_endpoint: `${ISSUER}/endsession`,
        response_types_supported: ["code"],
        subject_types_supported: ["public"],
        id_token_signing_alg_values_supported: ["RS256"],
      });
    case "/par": {
      const form = new URLSearchParams(await request.text());
      state = form.get("state") ?? "";
      nonce = form.get("nonce");
      return Response.json({ request_uri: "urn:example:par", expires_in: 60 }, { status: 201 });
    }
    case "/token":
      return Response.json({
        access_token: "opaque-access-token",
        token_type: "Bearer",
        expires_in: 3600,
        scope: "openid operations.read",
        id_token: idToken(),
      });
    default:
      return new Response(null, { status: 404 });
  }
}

function idToken(): string {
  const now = Math.floor(Date.now() / 1000);
  const encode = (value: object) => Buffer.from(JSON.stringify(value)).toString("base64url");
  const claims = {
    iss: ISSUER,
    aud: "ignis-web",
    sub: "leo",
    iat: now,
    exp: now + 3600,
    name: "Leo Losen",
    email: "leo@example.com",
    ...(nonce !== null && { nonce }),
  };
  return `${encode({ alg: "RS256" })}.${encode(claims)}.c2lnbmF0dXJl`;
}

/** Carries cookies from one response to the next request, as a browser would. */
class Browser {
  private readonly cookies = new Map<string, string>();

  request(path: string, method = "GET"): Request {
    const cookie = [...this.cookies].map(([name, value]) => `${name}=${value}`).join("; ");
    return new Request(`${APP}${path}`, {
      method,
      headers: { Cookie: cookie, Origin: APP, "Sec-Fetch-Site": "same-origin" },
    });
  }

  async send(
    handler: (request: Request) => Promise<Response>,
    path: string,
    method?: string,
  ): Promise<Response> {
    const response = await handler(this.request(path, method));
    for (const setCookie of response.headers.getSetCookie()) {
      const [pair = ""] = setCookie.split(";");
      const separator = pair.indexOf("=");
      const name = pair.slice(0, separator);
      if (setCookie.includes("Max-Age=0")) this.cookies.delete(name);
      else this.cookies.set(name, pair.slice(separator + 1));
    }
    return response;
  }
}
