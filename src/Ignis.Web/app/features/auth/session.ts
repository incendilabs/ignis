/*
 * Copyright (c) 2026, Incendi <info@incendi.no>
 *
 * SPDX-License-Identifier: BSD-3-Clause
 */

/** A signed-in user's session, independent of the auth library. Server-only: it carries the access token. */
export interface Session {
  accessToken: string;
  /** ISO 8601, or null when unknown. */
  accessTokenExpiresAt: string | null;
  scopes: string[];
  user: SessionUser | null;
}

export interface SessionUser {
  name: string;
  email: string;
}
