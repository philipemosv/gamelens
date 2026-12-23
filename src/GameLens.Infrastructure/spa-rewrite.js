// CloudFront Function (viewer request, cloudfront-js-2.0). Angular routes such as /games/814380
// are not files: send them to index.html. Files (a dot in the last segment) and everything under
// /data/ and /media/ go to S3 untouched, so a missing report stays a real 404 instead of HTML.
function handler(event) {
  var request = event.request;
  var uri = request.uri;
  if (uri.startsWith('/data/') || uri.startsWith('/media/')) {
    return request;
  }
  var last = uri.substring(uri.lastIndexOf('/') + 1);
  if (last.indexOf('.') === -1) {
    request.uri = '/index.html';
  }
  return request;
}
