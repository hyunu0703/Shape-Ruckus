import { grantPrototypeReward } from './prototype-shop.mjs';

export default {
  fetch(request, env) {
    if (new URL(request.url).pathname === '/api/prototype-shop') {
      return grantPrototypeReward(request, env);
    }

    return env.ASSETS.fetch(request);
  }
};
