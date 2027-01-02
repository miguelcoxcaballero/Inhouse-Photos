import { Body, Controller, ForbiddenException, Header, HttpCode, HttpStatus, Post, Req, Res } from '@nestjs/common';
import { ApiExcludeEndpoint, ApiTags } from '@nestjs/swagger';
import type { Request, Response } from 'express';
import type { LoginDetails } from 'src/services/auth.service.js';
import { Endpoint, HistoryBuilder } from 'src/decorators.js';
import { type AuthDto, LoginResponseDto } from 'src/dtos/auth.dto.js';
import {
  BrowserConfirmDto,
  BrowserPollDto,
  BrowserRequestDto,
  PairingClaimDto,
  PairingClaimResponseDto,
  PairingInviteDto,
  PairingPcConfirmDto,
  PairingPhoneActionDto,
  PairingRedeemDto,
  PairingStartResponseDto,
  PairingStatusResponseDto,
} from 'src/dtos/pairing.dto.js';
import { ApiTag, AuthType, ImmichCookie } from 'src/enum.js';
import { Auth, Authenticated, GetLoginDetails } from 'src/middleware/auth.guard.js';
import { PairingService } from 'src/services/pairing.service.js';
import { respondWithCookie } from 'src/utils/response.js';

// Only the verified manager and the gallery it opens on the same loopback
// origin can participate. No forwarded deployment, URL credential or API key.
export function checkBrowserOrigin(request: Request, manager = false) {
  const { host, origin, authorization } = request.headers;
  const port = Number(host?.split(':', 2)[1]);
  if (
    !host ||
    !/^127\.0\.0\.1:[1-9]\d{3,4}$/.test(host) ||
    port < 1024 ||
    port > 65_535 ||
    ['forwarded', 'x-forwarded-host', 'x-forwarded-for', 'x-forwarded-proto'].some((name) => name in request.headers) ||
    (manager
      ? origin !== undefined || !authorization?.startsWith('Bearer ') || request.headers['sec-fetch-site'] !== undefined
      : origin !== 'http://' + host ||
        request.headers['sec-fetch-site'] !== 'same-origin' ||
        !request.is('application/json'))
  ) {
    throw new ForbiddenException('Local desktop connection required');
  }
}

@ApiTags(ApiTag.Authentication)
@Controller('auth/pairing')
export class PairingController {
  constructor(private service: PairingService) {}

  @Post('browser/start')
  @ApiExcludeEndpoint()
  @Authenticated({ admin: true })
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.OK)
  startBrowser(@Req() request: Request, @Auth() auth: AuthDto, @GetLoginDetails() details: LoginDetails) {
    checkBrowserOrigin(request, true);
    return this.service.startBrowser(auth, details);
  }

  // The target has no session yet. Origin and one-time challenge checks are enforced below.
  @Post('browser/claim')
  @Authenticated({ public: true })
  @ApiExcludeEndpoint()
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.OK)
  async claimBrowser(
    @Req() request: Request,
    @Body() dto: BrowserRequestDto,
    @GetLoginDetails() details: LoginDetails,
  ) {
    checkBrowserOrigin(request);
    const { claimToken, code, expiresAt } = await this.service.claim(
      dto,
      details.deviceType || 'Browser',
      details.clientIp,
    );
    return { claimToken, code, expiresAt };
  }

  @Post('browser/confirm')
  @Authenticated({ public: true })
  @ApiExcludeEndpoint()
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.NO_CONTENT)
  confirmBrowser(@Req() request: Request, @Body() dto: BrowserConfirmDto, @GetLoginDetails() details: LoginDetails) {
    checkBrowserOrigin(request);
    this.service.confirmPhone(dto, dto.claimToken, dto.code, details.clientIp);
  }

  @Post('browser/finish')
  @Authenticated({ public: true })
  @ApiExcludeEndpoint()
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.OK)
  async finishBrowser(
    @Req() request: Request,
    @Res({ passthrough: true }) res: Response,
    @Body() dto: BrowserPollDto,
    @GetLoginDetails() details: LoginDetails,
  ) {
    checkBrowserOrigin(request);
    const { status } = this.service.phoneStatus(dto, dto.claimToken, details.clientIp);
    if (status !== 'ready') {
      return { status };
    }
    // Only the browser that confirmed the request receives its own fresh
    // session. Never put an access token in the JSON returned to JavaScript.
    const user = await this.service.redeem(dto, dto.claimToken, details);
    return respondWithCookie(
      res,
      { status: 'signed-in' },
      {
        isSecure: details.isSecure,
        values: [
          { key: ImmichCookie.AccessToken, value: user.accessToken },
          { key: ImmichCookie.AuthType, value: AuthType.Password },
          { key: ImmichCookie.IsAuthenticated, value: 'true' },
        ],
      },
    );
  }

  @Post('start')
  @Authenticated({ admin: true })
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.OK)
  @Endpoint({ summary: 'Start phone pairing', history: new HistoryBuilder().added('v3.1.0').alpha('v3.1.0') })
  start(@Auth() auth: AuthDto, @GetLoginDetails() details: LoginDetails): PairingStartResponseDto {
    return this.service.start(auth, details);
  }

  // Phones authenticate with the short-lived invitation and their own claim token until redemption.
  @Post('claim')
  @Authenticated({ public: true })
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.OK)
  @Endpoint({ summary: 'Claim phone pairing invite', history: new HistoryBuilder().added('v3.1.0').alpha('v3.1.0') })
  claim(@Body() dto: PairingClaimDto, @GetLoginDetails() details: LoginDetails): Promise<PairingClaimResponseDto> {
    return this.service.claim(dto.invite, dto.deviceName, details.clientIp);
  }

  @Post('status')
  @Authenticated({ admin: true })
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.OK)
  @Endpoint({ summary: 'Get PC pairing status', history: new HistoryBuilder().added('v3.1.0').alpha('v3.1.0') })
  status(@Auth() auth: AuthDto, @Body() dto: PairingInviteDto): PairingStatusResponseDto {
    return this.service.status(auth, dto.invite);
  }

  @Post('phone-status')
  @Authenticated({ public: true })
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.OK)
  @Endpoint({ summary: 'Get phone pairing status', history: new HistoryBuilder().added('v3.1.0').alpha('v3.1.0') })
  phoneStatus(@Body() dto: PairingRedeemDto, @GetLoginDetails() details: LoginDetails): PairingStatusResponseDto {
    return this.service.phoneStatus(dto.invite, dto.claimToken, details.clientIp);
  }

  @Post('phone-confirm')
  @Authenticated({ public: true })
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.OK)
  @Endpoint({ summary: 'Confirm pairing on phone', history: new HistoryBuilder().added('v3.1.0').alpha('v3.1.0') })
  phoneConfirm(@Body() dto: PairingPhoneActionDto, @GetLoginDetails() details: LoginDetails): PairingStatusResponseDto {
    return this.service.confirmPhone(dto.invite, dto.claimToken, dto.code, details.clientIp);
  }

  @Post('pc-confirm')
  @Authenticated({ admin: true })
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.OK)
  @Endpoint({ summary: 'Confirm pairing on PC', history: new HistoryBuilder().added('v3.1.0').alpha('v3.1.0') })
  pcConfirm(@Auth() auth: AuthDto, @Body() dto: PairingPcConfirmDto): PairingStatusResponseDto {
    return this.service.confirmPc(auth, dto.invite, dto.code);
  }

  @Post('redeem')
  @Authenticated({ public: true })
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.OK)
  @Endpoint({ summary: 'Redeem phone pairing invite', history: new HistoryBuilder().added('v3.1.0').alpha('v3.1.0') })
  redeem(@Body() dto: PairingRedeemDto, @GetLoginDetails() details: LoginDetails): Promise<LoginResponseDto> {
    return this.service.redeem(dto.invite, dto.claimToken, details);
  }

  @Post('cancel')
  @Authenticated({ admin: true })
  @Header('Cache-Control', 'no-store')
  @HttpCode(HttpStatus.NO_CONTENT)
  @Endpoint({ summary: 'Cancel phone pairing invite', history: new HistoryBuilder().added('v3.1.0').alpha('v3.1.0') })
  cancel(@Auth() auth: AuthDto, @Body() dto: PairingInviteDto): void {
    this.service.cancel(auth, dto.invite);
  }
}
