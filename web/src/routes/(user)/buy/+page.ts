import { Route } from '#lib/route.ts';
import { authenticate } from '#lib/utils/auth.ts';
import { redirect } from '@sveltejs/kit';
import type { PageLoad } from './$types';

export const load = (async ({ url }) => {
  await authenticate(url);
  redirect(302, Route.photos());
}) satisfies PageLoad;
