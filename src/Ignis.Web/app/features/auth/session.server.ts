/*
 * Copyright (c) 2026, Incendi <info@incendi.no>
 *
 * SPDX-License-Identifier: BSD-3-Clause
 */

import { readSession } from "./auth-adapter.server";
import { redirectToLogin } from "./login-redirect";
import type { Session } from "./session";
import { SessionStatus } from "./session-status";

export interface SessionState {
  status: SessionStatus;
  session: Session | null;
}

/**
 * Resolves the request's session into ANONYMOUS/VALID/EXPIRED, keeping "expired"
 * distinct from "never logged in" so the UI can prompt a re-login.
 */
export async function getSessionStateFromRequest(request: Request): Promise<SessionState> {
  const session = await readSession(request);
  if (session === null) return { status: SessionStatus.Anonymous, session: null };

  const expiresAt = session.accessTokenExpiresAt;
  const expired = expiresAt !== null && Date.parse(expiresAt) <= Date.now();
  return { status: expired ? SessionStatus.Expired : SessionStatus.Valid, session };
}

/**
 * Returns the session only while its access token is still valid, or null
 * otherwise (expired, missing, or tampered).
 */
export async function getSessionFromRequest(request: Request): Promise<Session | null> {
  const state = await getSessionStateFromRequest(request);
  return state.status === SessionStatus.Valid ? state.session : null;
}

/**
 * The session, for loaders that require a signed-in user — or a thrown
 * redirect to login that returns to the requested URL after the OAuth flow.
 */
export async function requireSession(request: Request): Promise<Session> {
  const session = await getSessionFromRequest(request);
  if (session === null) throw redirectToLogin(request);
  return session;
}
