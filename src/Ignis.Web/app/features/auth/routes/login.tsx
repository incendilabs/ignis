/*
 * Copyright (c) 2026, Incendi <info@incendi.no>
 *
 * SPDX-License-Identifier: BSD-3-Clause
 */

import { redirect } from "react-router";

import type { Route } from "./+types/login";
import { isEnabled } from "../config.server";
import { startLogin } from "../auth-adapter.server";

export function loader({ request }: Route.LoaderArgs) {
  return isEnabled() ? startLogin(request) : redirect("/");
}
