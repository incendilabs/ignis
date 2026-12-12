/*
 * Copyright (c) 2026, Incendi <info@incendi.no>
 *
 * SPDX-License-Identifier: BSD-3-Clause
 */

import {
  createFidesAuth,
  fetchCookieStore,
  type CookieStore,
  type FidesAuth,
} from "@eventuras/fides-auth/server";

import { env } from "#app/env.server";
import { Logger } from "#app/logger";

import { appUrl, oauth } from "./config.server";
import { requestedPage } from "./login-redirect";
import type { Session } from "./session";

let instance: FidesAuth | undefined;

// Created on first use: a deployment without auth doesn't set its env vars.
function auth(): FidesAuth {
  instance ??= createFidesAuth({
    oauthConfig: oauth(),
    secret: env("IGNIS_WEB_SESSION_SECRET"),
    postLogoutRedirectUri: appUrl(),
    validateReturnTo,
    loginSuccessParam: false,
    onLoginError: ({ stage }) =>
      stage === "login" ? new Response(null, { status: 503 }) : undefined,
    logger: Logger,
  });
  return instance;
}

/** Redirects to the authorization server, remembering `?returnTo=` for after the login. */
export async function startLogin(request: Request): Promise<Response> {
  const response = await withCookies(request, (cookies) => auth().handleOidcLogin(request, cookies));
  if (response.status === 503) throw new Error("Authorization server unavailable");
  return response;
}

/** Handles the OAuth callback: starts the session and returns to the requested page. */
export function completeLogin(request: Request): Promise<Response> {
  return withCookies(request, (cookies) => auth().handleOidcCallback(request, cookies));
}

/** Ends the session here and at the authorization server, which sends the user back home. */
export function logout(request: Request): Promise<Response> {
  return withCookies(request, (cookies) => auth().handleOidcLogout(request, cookies));
}

/** The request's session, also when its access token has expired, or null when there is none. */
export async function readSession(request: Request): Promise<Session | null> {
  const { session, tokens } = await auth().readSessionWithTokens(fetchCookieStore(request));
  if (!session || !tokens.accessToken) return null;

  return {
    accessToken: tokens.accessToken,
    accessTokenExpiresAt: tokens.accessTokenExpiresAt ?? null,
    scopes: session.scopes ?? [],
    user: session.user
      ? { name: session.user.name ?? "", email: session.user.email ?? "" }
      : null,
  };
}

async function withCookies(
  request: Request,
  handle: (cookies: CookieStore) => Promise<Response>,
): Promise<Response> {
  const cookies = fetchCookieStore(request);
  return cookies.apply(await handle(cookies));
}

function validateReturnTo(returnTo: string): string | null {
  const url = URL.parse(returnTo, appUrl());
  return url?.origin === appUrl() ? requestedPage(url) : null;
}
