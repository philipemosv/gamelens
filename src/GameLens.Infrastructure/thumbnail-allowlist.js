// CloudFront Function (viewer request, cloudfront-js-2.0) on /store_item_assets/*, the Steam CDN
// origin. Only two exact files of a game pass: the small capsule (search) and the wide key art
// (report background, D-046). Without this, the distribution would proxy any file of Steam's CDN
// for anyone (D-043). Exact names, never a wildcard. Query strings are dropped from the request.
function handler(event) {
  var request = event.request;
  if (/^\/store_item_assets\/steam\/apps\/[0-9]{1,10}\/(capsule_231x87|library_hero)\.jpg$/.test(request.uri)) {
    request.querystring = {};
    return request;
  }
  return { statusCode: 403, statusDescription: 'Forbidden' };
}
