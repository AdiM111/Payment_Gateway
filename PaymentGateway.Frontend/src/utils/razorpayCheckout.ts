import type { ProviderCheckoutSessionDto } from '../types/gateway';

export interface RazorpaySuccessPayload {
  razorpay_payment_id: string;
  razorpay_order_id: string;
  razorpay_signature: string;
}

export interface RazorpayFailureEvent {
  error?: {
    code?: string;
    description?: string;
    reason?: string;
  };
}

export type RazorpayCheckoutResult =
  | { status: 'completed'; payload: RazorpaySuccessPayload }
  | { status: 'cancelled' }
  | { status: 'failed'; code: string; description: string };

interface RazorpaySdkInstance {
  open: () => void;
  on: (event: 'payment.failed', handler: (event: RazorpayFailureEvent) => void) => void;
}

interface RazorpaySdkConstructor {
  new (options: Record<string, unknown>): RazorpaySdkInstance;
}

declare global {
  interface Window {
    Razorpay?: RazorpaySdkConstructor;
  }
}

const DEFAULT_SCRIPT_URL = 'https://checkout.razorpay.com/v1/checkout.js';

export function loadRazorpayCheckoutScript(scriptUrl = DEFAULT_SCRIPT_URL): Promise<void> {
  if (typeof window === 'undefined') {
    return Promise.reject(new Error('Razorpay Checkout requires a browser environment.'));
  }

  if (window.Razorpay) {
    return Promise.resolve();
  }

  const existingScript = document.querySelector<HTMLScriptElement>(
    `script[src="${scriptUrl}"]`,
  );
  if (existingScript) {
    return new Promise((resolve, reject) => {
      existingScript.addEventListener('load', () => resolve(), { once: true });
      existingScript.addEventListener(
        'error',
        () => reject(new Error('Failed to load official Razorpay Checkout script.')),
        { once: true },
      );
    });
  }

  return new Promise((resolve, reject) => {
    const script = document.createElement('script');
    script.src = scriptUrl;
    script.async = true;
    script.onload = () => {
      if (window.Razorpay) {
        resolve();
      } else {
        reject(new Error('Razorpay Checkout SDK did not initialize properly.'));
      }
    };
    script.onerror = () => reject(new Error('Failed to load official Razorpay Checkout SDK.'));
    document.body.appendChild(script);
  });
}

export async function launchRazorpayCheckout(
  session: ProviderCheckoutSessionDto,
  description?: string | null,
): Promise<RazorpayCheckoutResult> {
  await loadRazorpayCheckoutScript(session.checkoutScriptUrl || DEFAULT_SCRIPT_URL);

  if (!window.Razorpay) {
    throw new Error('Razorpay Checkout SDK is unavailable.');
  }

  const RazorpayCtor = window.Razorpay;

  return new Promise<RazorpayCheckoutResult>((resolve) => {
    let settled = false;
    const settle = (result: RazorpayCheckoutResult) => {
      if (!settled) {
        settled = true;
        resolve(result);
      }
    };

    const instance = new RazorpayCtor({
      key: session.publishableKeyId,
      amount: session.amountMinorUnits,
      currency: session.currency,
      name: 'Payment Gateway Checkout',
      description: description || `Order ${session.orderId}`,
      order_id: session.orderId,
      handler: (response: RazorpaySuccessPayload) => {
        settle({ status: 'completed', payload: response });
      },
      modal: {
        ondismiss: () => {
          settle({ status: 'cancelled' });
        },
      },
    });

    instance.on('payment.failed', (failure: RazorpayFailureEvent) => {
      settle({
        status: 'failed',
        code: failure.error?.code || 'checkout_payment_failed',
        description:
          failure.error?.description ||
          failure.error?.reason ||
          'Razorpay checkout reported a payment failure.',
      });
    });

    instance.open();
  });
}
