import unittest

from crawler.reuse_routes import missing, pending, require


class ReusedRouteTests(unittest.TestCase):
    def test_display_only_without_memory_is_still_pending(self):
        row = dict(source_jp='声優', review_only=True, ui_runtime_hit=False,
                   translation_ko_suggestion='', context={'endpoint':'/album', 'path_pattern':'list[].cv'})
        other = dict(row, context={'endpoint':'/detail','path_pattern':'list[*].cv'})
        result = list(pending([row, row, other, dict(row, source_jp='題',ui_runtime_hit=True)]))
        self.assertEqual([(r['endpoint'], r['path']) for r in result],
                         [('/album','list[*].cv'),('/detail','list[*].cv')])
        self.assertTrue(all(not r['auto_publish'] for r in result))

    def test_wrong_path_and_partial_do_not_count(self):
        route = dict(endpoint='/detail', path='list[].cv',source_jp='声優')
        api = {'/book':{'list[*].cv':{'声優':'성우'}},'/detail':{'list[*].cv':{'声優':'성우声'}}}
        with self.assertRaisesRegex(ValueError, 'Incomplete text routes'):
            require([route],api,[])
        api['/detail']['list[*].cv']['声優']='성우'
        require([route],api,[])

    def test_scoped_pattern_cannot_cover_other_list(self):
        paths = ['achievement_list[].name', 'mission_category_list[][].name']
        rule = dict(endpoint='/mission_index', method='POST', paths=paths[:1],
                    source_regex='^【ログイン】冒険([0-9]+)日目$',ko_format='【로그인】모험 {0}일째')
        routes = [dict(endpoint='/mission_index',path=p,source_jp='【ログイン】冒険555日目') for p in paths]
        self.assertEqual(list(missing(routes,{},[rule])), routes[1:])
        rule['paths']=paths
        require(routes,{},[rule])
        rule['method']='UI'
        self.assertEqual(list(missing(routes,{},[rule])), routes)
