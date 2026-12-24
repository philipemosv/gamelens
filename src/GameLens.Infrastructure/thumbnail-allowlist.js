// CloudFront Function (viewer request, cloudfront-js-2.0) on /store_item_assets/*, the Steam CDN
// origin. Only the small capsule of a game passes: without this, the distribution would proxy any
// file of Steam's CDN for anyone (D-043). Query strings are dropped from the request.
function handler(event) {
  var request = event.request;
  if (/^\/store_item_assets\/steam\/apps\/[0-9]{1,10}\/capsule_231x87\.jpg$/.test(request.uri)) {
    request.querystring = {};
    return request;
  }
  return { statusCode: 403, statusDescription: 'Forbidden' };
}
