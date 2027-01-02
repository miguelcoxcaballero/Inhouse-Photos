import { ForbiddenException } from '@nestjs/common';
import type { Request, Response } from 'express';
import { vi } from 'vitest';
import { PairingController, checkBrowserOrigin } from 'src/controllers/pairing.controller.js';
import { ImmichCookie } from 'src/enum.js';
import type { LoginDetails } from 'src/services/auth.service.js';
import type { PairingService } from 'src/services/pairing.service.js';

const host = '127.0.0.1:30200';
const sameOrigin = { host, origin: 'http://' + host, 'sec-fetch-site': 'same-origin' };
const request = (headers: Record<string, string>, json = true) =>
  ({ headers, is: () => (json ? 'application/json' : false) }) as unknown as Request;

describe('Local Windows sign-in', () => {
  it('requires the exact loopback origin for the gallery and a native authenticated client for start', () => {
    expect(() => checkBrowserOrigin(request(sameOrigin))).not.toThrow();
    expect(() => checkBrowserOrigin(request({ host, authorization: 'Bearer local' }), true)).not.toThrow();
    expect(() => checkBrowserOrigin(request({ host }), true)).toThrow(ForbiddenException);
    expect(() => checkBrowserOrigin(request({ ...sameOrigin, authorization: 'Bearer local' }), true)).toThrow(
      ForbiddenException,
    );
    expect(() => checkBrowserOrigin(request(sameOrigin, false))).toThrow(ForbiddenException);
    for (const invalid of [
      { ...sameOrigin, origin: 'http://127.0.0.1:30201' },
      { ...sameOrigin, 'sec-fetch-site': 'cross-site' },
      { ...sameOrigin, 'x-forwarded-host': 'public.example' },
      { ...sameOrigin, host: 'example.org', origin: 'https://example.org' },
      { ...sameOrigin, host: '127.0.0.1:1023', origin: 'http://127.0.0.1:1023' },
      { ...sameOrigin, host: '127.0.0.1:65536', origin: 'http://127.0.0.1:65536' },
    ]) {
      expect(() => checkBrowserOrigin(request(invalid))).toThrow(ForbiddenException);
    }
  });

  it('returns no account or session credentials in the browser response', async () => {
    const res = { cookie: vi.fn() } as unknown as Response;
    const service = {
      claim: vi.fn().mockResolvedValue({
        claimToken: 'temporary',
        code: '112233',
        expiresAt: 'soon',
        accountEmail: 'private',
        accountName: 'private',
      }),
      phoneStatus: vi.fn().mockReturnValueOnce({ status: 'phone-confirmed' }).mockReturnValueOnce({ status: 'ready' }),
      redeem: vi.fn().mockResolvedValue({ accessToken: 'browser-session', userEmail: 'private' }),
    };
    const controller = new PairingController(service as unknown as PairingService);
    const req = request(sameOrigin);
    const details = { clientIp: '127.0.0.1', isSecure: false } as LoginDetails;
    const dto = { requestId: 'a'.repeat(32), claimToken: 'temporary' };
    expect(await controller.claimBrowser(req, dto, details)).toEqual({
      claimToken: 'temporary',
      code: '112233',
      expiresAt: 'soon',
    });
    expect(await controller.finishBrowser(req, res, dto, details)).toEqual({ status: 'phone-confirmed' });
    expect(res.cookie).not.toHaveBeenCalled();
    expect(await controller.finishBrowser(req, res, dto, details)).toEqual({ status: 'signed-in' });
    expect(res.cookie).toHaveBeenCalledWith(
      ImmichCookie.AccessToken,
      'browser-session',
      expect.objectContaining({ httpOnly: true, sameSite: 'lax' }),
    );
  });
});
