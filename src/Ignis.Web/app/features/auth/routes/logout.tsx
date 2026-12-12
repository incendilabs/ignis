/*
 * Copyright (c) 2026, Incendi <info@incendi.no>
 *
 * SPDX-License-Identifier: BSD-3-Clause
 */

import { redirect } from "react-router";

import type { Route } from "./+types/logout";
import { logout } from "../auth-adapter.server";

// POST-only so a prefetch or stray GET can't silently log the user out.
export function action({ request }: Route.ActionArgs) {
  return logout(request);
}

// A direct GET (e.g. a stale link) just bounces home without clearing anything.
export function loader() {
  return redirect("/");
}
